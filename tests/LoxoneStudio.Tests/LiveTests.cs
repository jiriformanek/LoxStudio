using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class LiveTests
{
    private const string Serial = "504F94A12233";
    private const string Uuid = "12345678-9abc-def0-1122334455667788";
    private static readonly Guid Id = new("12345678-9abc-def0-1122-334455667788");
    private static readonly byte[] Structure = """
        {"msInfo":{"serialNr":"504f94a12233"},"rooms":{"r":{"name":"Study"}},
         "controls":{"c":{"room":"r","name":"Desk","uuidAction":"11112222-3333-4444-5555666677778888","states":{"active":"12345678-9abc-def0-1122334455667788"},
           "subControls":{"s":{"name":"Lamp","states":{"levels":["11111111-2222-3333-4444555566667777"]}}}}}}
        """u8.ToArray();

    [Fact]
    public void RoomAssetsReadExactHardwareAndIndependentLightCircuits()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="DigitalIn" U="11111111-2222-3333-4444555566667777"><Co K="Q" U="deviceQ"/></C>
              <C Type="Actor" U="relay1"><Co K="I" U="ri1"/></C>
              <C Type="Actor" U="relay2"><Co K="I" U="ri2"/></C>
              <C Type="Page" U="p" Title="205">
                <C Type="InputRef" U="button" Ref="11111111-2222-3333-4444555566667777">
                  <Co K="AI" U="bi"><In Input="deviceQ"/></Co><Co K="AQ" U="bq"/>
                </C>
                <C Type="AutoJalousie" U="aaaaaaaa-bbbb-cccc-ddddeeeeeeeeeeee"/>
                <C Type="LightController2" U="bbbbbbbb-cccc-dddd-eeeeffffffffffff">
                  <Co K="AQ1" U="light1"/><Co K="AQ2" U="light2"/>
                </C>
                <C Type="OutputRef" U="out1" Ref="relay1"><Co K="AI" U="oi1"><In Input="light1"/></Co></C>
                <C Type="OutputRef" U="out2" Ref="relay2"><Co K="AI" U="oi2"><In Input="light2"/></Co></C>
              </C>
            </C></ControlList>
            """u8);
        var button = new RoomItem("Buttons", "Button") { Reference = "button", ContactCount = 2 };
        var window = new RoomItem("Windows", "Window", "aaaaaaaa-bbbb-cccc-ddddeeeeeeeeeeee")
            { OpenReference = "button", InvertContact = true };
        var first = new RoomItem("Lights", "Desk") { Reference = "out1" };
        var second = new RoomItem("Lights", "Wall") { Reference = "out2" };
        var room = new StudioPage("room/205", "Study", new() { ["p"] = "Shades" }) { Items = [button, window, first, second] };
        var program = new SubgraphProgram([], []) { StudioPages = [room] };
        Guid raw = new("11111111-2222-3333-4444-555566667777");
        Guid shade = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var position = Guid.NewGuid();
        var up = Guid.NewGuid();
        var lamp1 = Guid.NewGuid();
        var lamp2 = Guid.NewGuid();
        var resolver = new LiveSignalResolver(source,
        [
            new(position, "Shade position", shade, "position"),
            new(up, "Shade up", shade, "up"),
            new(lamp1, "Desk", Key: "active", Action: "bbbbbbbb-cccc-dddd-eeeeffffffffffff/AI1", Type: "Switch"),
            new(lamp2, "Wall", Key: "active", Action: "bbbbbbbb-cccc-dddd-eeeeffffffffffff/AI2", Type: "Switch")
        ]);
        Dictionary<Guid, LiveValue> readings = new() { [raw] = new(1), [position] = new(.75), [up] = new(0), [lamp1] = new(1), [lamp2] = new(0) };
        RoomLiveValue Read(RoomItem item) => RoomLiveBinding.Item(program, room, item, resolver).Read(readings);
        Assert.Equal(new bool?[] { true, null }, Read(button).Contacts);
        Assert.False(Read(window).WindowOpen);
        Assert.Equal(.75, Read(window).ShadePosition);
        Assert.True(Read(first).Active);
        Assert.False(Read(second).Active);
        readings[raw] = new(0);
        Assert.True(Read(window).WindowOpen);
        Assert.False(Read(button).Contacts![0]);
        var contactOnly = Read(window with { Block = null });
        Assert.Equal("Window open", contactOnly.Summary);
        Assert.Null(contactOnly.ShadePosition);
    }

    [Fact]
    public void HardwareQueriesOnlyAcceptTheAddressedScalarStatus()
    {
        var query = new LiveIoQuery(Id, true);
        Assert.Equal("jdev/sps/io/" + Uuid + "/state", query.Command);
        using var response = JsonDocument.Parse("""{"control":"dev/sps/io/12345678-9abc-def0-1122334455667788","value":"23.5","Code":"200"}""");
        Assert.True(LiveIoQuery.TryReply(response.RootElement, out var id, out var value, out bool accepted));
        Assert.Equal(Id, id);
        Assert.True(accepted);
        Assert.Equal(23.5, value.Number);
        using var denied = JsonDocument.Parse("""{"control":"dev/sps/io/12345678-9abc-def0-1122334455667788","Code":"403"}""");
        Assert.True(LiveIoQuery.TryReply(denied.RootElement, out _, out value, out accepted));
        Assert.False(accepted);
        Assert.Null(value.Number);
    }

    [Fact]
    public void CatalogChecksSerialAndIncludesSubcontrols()
    {
        var mismatch = Assert.Throws<InvalidDataException>(() => LiveStates.Catalog(Structure, "AAAAAAAAAAAA"));
        Assert.Contains("AAAAAAAAAAAA", mismatch.Message);
        Assert.Contains(Serial, mismatch.Message);
        var states = LiveStates.Catalog(Structure, Serial);
        Assert.Equal(2, states.Length);
        Assert.Equal(Uuid, states.Single(s => s.Name == "Study / Desk · active").Uuid);
        Assert.Equal(new Guid("11112222-3333-4444-5555-666677778888"), states.Single(s => s.Id == Id).Control);
        Assert.Contains(states, s => s.Name == "Study / Desk / Lamp · levels[0]");
    }

    [Fact]
    public void LiveAcceptsEquivalentSerialFormattingAndChecksWrappedStructures()
    {
        var json = Encoding.UTF8.GetString(Structure).Replace("504f94a12233", " 50:4f:94:a1:22:33 ");
        var wrapped = Encoding.UTF8.GetBytes("\uFEFF{\"LL\":{\"Code\":\"200\",\"value\":" + json + "}}");
        Assert.Equal(2, LiveStates.Catalog(wrapped, Serial).Length);
        Assert.Throws<InvalidDataException>(() => LiveStates.Catalog(wrapped, Gen1Serial));
    }

    [Theory]
    [InlineData("""{"LL":{"code":"403","value":"private response"}}""", "code 403")]
    [InlineData("""{"LL":{"Code":404}}""", "code 404")]
    [InlineData("""{"LL":{"Code":200,"value":"ok"}}""", "acknowledgement")]
    [InlineData("""{"controls":{}}""", "missing msInfo.serialNr")]
    [InlineData("""{"msInfo":{"serialNr":null},"controls":{}}""", "invalid msInfo.serialNr")]
    [InlineData("""{"msInfo":{"serialNr":"000000000000"},"controls":{}}""", "invalid msInfo.serialNr")]
    [InlineData("""{"msInfo":{"serialNr":"504F94A12233private response"},"controls":{}}""", "invalid msInfo.serialNr")]
    [InlineData("""{"msInfo":{"serialNr":"504F94A12233"}}""", "no controls")]
    [InlineData("private response", "valid JSON")]
    public void StructureFailuresAreDistinctFromARealSerialMismatch(string data, string reason)
    {
        var failure = Assert.Throws<InvalidDataException>(() => LiveStates.Catalog(Encoding.UTF8.GetBytes(data), Serial));
        Assert.Contains(reason, failure.Message);
        Assert.DoesNotContain("private response", failure.Message);
        Assert.DoesNotContain("Miniserver reports", failure.Message);
    }

    [Fact]
    public void PaddedUtf8AndBadPackets()
    {
        var table = new byte[80];
        Id.TryWriteBytes(table);
        table[32] = 3;
        "Č1"u8.CopyTo(table.AsSpan(36));
        Guid.NewGuid().TryWriteBytes(table.AsSpan(40));
        table[72] = 1;
        table[76] = 65;
        var states = LiveStates.Decode(3, table);
        Assert.Equal(2, states.Count);
        Assert.Equal("Č1", states[Id].Text);
        Assert.False(states[Id].Active);
        Assert.Throws<InvalidDataException>(() => LiveStates.Decode(3, table[..79]));
        Assert.Throws<InvalidDataException>(() => LiveStates.Decode(2, table[..23]));
        table[35] = 255;
        Assert.Throws<InvalidDataException>(() => LiveStates.Decode(3, table));
    }

    [Fact]
    public void MatchesRealConnectorOnlyAndResetsManualLink()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="DigitalIn" U="device"><Co K="Q" U="12345678-9abc-def0-1122334455667788"/></C>
              <C Type="Actor" U="actor"/>
              <C Type="Page" Title="Test" U="p">
                <C Type="InputRef" Ref="device" U="sensor">
                  <Co K="I" U="i"><In Input="12345678-9abc-def0-1122334455667788"/></Co><Co K="Q" U="q"/>
                </C>
                <C Type="OutputRef" Ref="actor" U="a"><Co K="AI" U="o"/></C>
              </C>
            </C></ControlList>
            """u8);
        var call = new PageCall("Test", "Pulse", new() { ["trigger"] = new("DigitalIn", "Q") },
            new() { ["active"] = new("Actor", "AI") });
        var program = SubgraphTests.Example() with { Instances = [call] };
        var map = new LiveBindings(source, program, SubgraphCompiler.Preview(program).Single(), new HashSet<Guid> { Id });
        Assert.Null(map.Warning);
        Assert.Equal(Id, map.State("timer.in.InputTrigger"));
        Assert.Null(map.State("timer.out.Q"));
        Assert.Empty(map.Overlay(new Dictionary<Guid, LiveValue>()));
        var other = Guid.NewGuid();
        map.Link("timer.in.InputTrigger", other);
        Assert.Equal(other, map.State("in.trigger"));
        var values = map.Overlay(new Dictionary<Guid, LiveValue> { [other] = new(0) });
        Assert.Equal("0", values["in.trigger"].Display);
        Assert.False(values["timer.in.InputTrigger"].Active);
        map.Link("in.trigger", null);
        Assert.Equal(Id, map.State("timer.in.InputTrigger"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task RejectsUnknownAndChangedCertificatesBeforeLogin(string pin)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var issued = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var cert = X509CertificateLoader.LoadPkcs12(issued.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var client = LiveConnection.Run("127.0.0.1", port, pin, "tester", "private", "", Serial,
            _ => Assert.Fail("Unexpected catalog"), _ => Assert.Fail("Unexpected reading"), ct);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var tls = new SslStream(peer.GetStream());
        try { await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, ct); }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { }
        var error = await Assert.ThrowsAsync<LiveCertificateException>(() => client);
        Assert.Equal(cert.GetCertHashString(HashAlgorithmName.SHA256), error.Fingerprint);
        Assert.DoesNotContain("private", error.Message);
        if (pin != "") Assert.Contains("changed", error.Message);
    }

    [Fact]
    public void UsesProjectSerialForLocalTlsAndPreservesCustomHostNames()
    {
        Assert.Equal("192-168-0-77.504f94a12233.dyndns.loxonecloud.com", LiveConnection.TlsName("192.168.0.77", Serial));
        Assert.Equal("studio.test", LiveConnection.TlsName("studio.test", Serial));
        Assert.Throws<InvalidDataException>(() => LiveConnection.TlsName("127.0.0.1", "invalid"));
    }

    private const string Gen1Serial = "504F94112233";

    private static async Task ServePublicKey(TcpListener listener, RSA key, CancellationToken ct, bool inline = false)
    {
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var stream = peer.GetStream();
        using var reader = new StreamReader(stream);
        Assert.Equal("GET /jdev/sys/getPublicKey HTTP/1.1", await reader.ReadLineAsync(ct));
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
            Assert.DoesNotContain("Authorization", line);
        string pem = key.ExportSubjectPublicKeyInfoPem().Replace("PUBLIC KEY", "CERTIFICATE");
        if (inline) pem = pem.ReplaceLineEndings("");
        byte[] body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { LL = new { Code = 200, value = pem } });
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n" +
            $"Content-Length: {body.Length}\r\n\r\n"), ct);
        await stream.WriteAsync(body, ct);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AAAAAAAABBBBBBBBCCCCCCCCDDDDDDDDEEEEEEEEFFFFFFFF0000000011111111")]
    public async Task Gen1ChecksKeyBeforeWebSocketOrCredentials(string pin)
    {
        Assert.True(Gen1Commands.IsGen1("504f941abcde"));
        Assert.True(Gen1Commands.IsGen1("EEE000ABCDEF"));
        Assert.False(Gen1Commands.IsGen1(Serial));
        Assert.False(Gen1Commands.IsGen1(null));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var key = RSA.Create(2048);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var client = LiveConnection.Run("127.0.0.1", port, pin, "tester", "private", "", Gen1Serial,
            _ => Assert.Fail(), _ => Assert.Fail(), timeout.Token);
        await ServePublicKey(listener, key, timeout.Token);
        var rejected = await Assert.ThrowsAsync<LiveCertificateException>(() => client);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())), rejected.Fingerprint);
        Assert.False(listener.Pending());
        if (pin != "") Assert.Contains("changed", rejected.Message);
    }

    [Theory]
    [InlineData(true, false, 0, true, null)]
    [InlineData(true, false, 1, true, null)]
    [InlineData(true, false, 1, false, null)]
    [InlineData(false, false, 0, true, null)]
    [InlineData(true, true, 0, true, null)]
    [InlineData(true, false, 1, true, "accepted")]
    [InlineData(false, false, 0, true, "accepted")]
    [InlineData(true, false, 1, true, "closed")]
    [InlineData(true, false, 1, true, "refused")]
    [InlineData(true, false, 1, true, "denied rights")]
    [InlineData(false, false, 0, true, "wrong serial")]
    public async Task LoopbackSignInSubscriptionAndUpdates(bool gen1, bool shortBinary, int fileKind, bool textFrame, string? restart)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var issued = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Windows Schannel needs a key container for a TLS server certificate.
        using var cert = X509CertificateLoader.LoadPkcs12(issued.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new List<double?>();
        var polled = new List<double?>();
        var rawQuery = new LiveIoQuery(Guid.NewGuid(), true);
        bool poll = gen1 && fileKind == 1 && textFrame && restart == null && !shortBinary;
        LiveState[]? catalog = null;
        int verified = 0;
        string pin = gen1 ? Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())) :
            cert.GetCertHashString(HashAlgorithmName.SHA256);
        var client = restart == null ? LiveConnection.Run("127.0.0.1", port, pin,
            "test user", "private", "123456", gen1 ? Gen1Serial : Serial, states => catalog = states,
            values =>
            {
                Assert.Single(values);
                if (values.TryGetValue(rawQuery.Id, out var raw)) polled.Add(raw.Number);
                else received.Add(values[Id].Number);
            }, ct,
            projectVerified: () => Interlocked.Increment(ref verified), ioQueries: poll ? () => [rawQuery] : null) :
            LiveConnection.Restart("127.0.0.1", port, pin, "test user", "private", "123456", gen1 ? Gen1Serial : Serial, ct,
            projectVerified: () => Interlocked.Increment(ref verified));

        if (gen1) await ServePublicKey(listener, key, ct, inline: true);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var tls = gen1 ? null : new SslStream(peer.GetStream());
        string expectedName = gen1 ? "127.0.0.1" : "127-0-0-1.504f94a12233.dyndns.loxonecloud.com";
        if (tls != null)
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, ct);
            Assert.Equal(expectedName, tls.TargetHostName);
        }
        Stream transport = gen1 ? peer.GetStream() : tls!;
        using var reader = new StreamReader(transport);
        Assert.Equal("GET /ws/rfc6455 HTTP/1.1", await reader.ReadLineAsync(ct));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
        {
            var fields = line.Split(':', 2);
            headers[fields[0]] = fields[1].Trim();
        }
        Assert.Equal("remotecontrol", headers["Sec-WebSocket-Protocol"]);
        Assert.Equal($"{expectedName}:{port}", headers["Host"]);
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(
            headers["Sec-WebSocket-Key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await transport.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Protocol: remotecontrol\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n"), ct);
        using var socket = WebSocket.CreateFromStream(transport, true, "remotecontrol", Timeout.InfiniteTimeSpan);
        async Task<string> Read()
        {
            var buffer = new byte[1024];
            var part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            Assert.True(part.EndOfMessage);
            return Encoding.UTF8.GetString(buffer, 0, part.Count);
        }
        async Task Send(int kind, byte[] bytes, int? announced = null, bool estimate = false, bool emptyEnd = false,
            bool asText = false)
        {
            byte[] header = [3, (byte)kind, 0, 0, 0, 0, 0, 0];
            if (estimate) header[2] = 0x80;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), announced ?? bytes.Length);
            await socket.SendAsync(header, WebSocketMessageType.Binary, true, ct);
            var type = kind == 0 || asText ? WebSocketMessageType.Text : WebSocketMessageType.Binary;
            await socket.SendAsync(bytes.AsMemory(0, 3), type, false, ct);
            await socket.SendAsync(bytes.AsMemory(3), type, !emptyEnd, ct);
            if (emptyEnd) await socket.SendAsync(ReadOnlyMemory<byte>.Empty, type, true, ct);
        }
        using var aes = Aes.Create();
        if (gen1)
        {
            var exchange = await Read();
            const string prefix = "jdev/sys/keyexchange/";
            Assert.StartsWith(prefix, exchange);
            string secret = Encoding.ASCII.GetString(key.Decrypt(Convert.FromBase64String(exchange[prefix.Length..]), RSAEncryptionPadding.Pkcs1));
            aes.Key = Convert.FromHexString(secret.Split(':')[0]);
            aes.IV = Convert.FromHexString(secret.Split(':')[1]);
            Assert.Equal(256, aes.KeySize);
            await Send(0, """{"LL":{"Code":200,"value":"ok"}}"""u8.ToArray());
        }
        string? salt = null;
        async Task<string> ReadLogin()
        {
            string cmd = await Read();
            if (!gen1) return cmd;
            const string prefix = "jdev/sys/fenc/";
            Assert.StartsWith(prefix, cmd);
            byte[] cipher = Convert.FromBase64String(Uri.UnescapeDataString(cmd[prefix.Length..]));
            string plain = Encoding.UTF8.GetString(aes.DecryptCbc(cipher, aes.IV, PaddingMode.None)).TrimEnd('\0');
            var fields = plain.Split('/', salt == null ? 3 : 4);
            Assert.Equal(salt == null ? "salt" : "nextSalt", fields[0]);
            if (salt != null) Assert.Equal(salt, fields[1]);
            Assert.NotEqual(salt, fields[^2]);
            salt = fields[^2];
            return fields[^1];
        }
        Task Respond(byte[] json) => Send(0, gen1 ? Encoding.ASCII.GetBytes(Convert.ToBase64String(
            aes.EncryptCbc(json, aes.IV, PaddingMode.Zeros))) : json);
        Assert.Equal("jdev/sys/getkey2/test%20user", await ReadLogin());
        await Respond("""{"LL":{"Code":200,"value":{"key":"0a0b","salt":"salt","hashAlg":"SHA256"}}}"""u8.ToArray());
        var signIn = await ReadLogin();
        var pw = Convert.ToHexString(SHA256.HashData("private:salt"u8));
        string Hash(string value) => Convert.ToHexStringLower(HMACSHA256.HashData(new byte[] { 10, 11 }, Encoding.UTF8.GetBytes(value)));
        int permission = restart == null ? 2 : 258;
        Assert.StartsWith($"jdev/sys/getjwt/{Hash("test user:" + pw)}/test%20user/{permission}/", signIn);
        Assert.EndsWith("/LoxoneStudio?otp=" + Hash("123456"), signIn);
        int granted = restart == "denied rights" ? 2 : permission;
        await Respond(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            LL = new { code = "200", value = new { token = "session", tokenRights = granted } }
        }));
        if (restart == "denied rights")
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => client);
            Assert.Contains("did not grant the requested system-level", error.Message);
            Assert.Equal(0, Volatile.Read(ref verified));
            return;
        }
        Assert.Equal("data/LoxAPP3.json", await Read());
        Assert.Equal(0, Volatile.Read(ref verified));
        // A 303199-byte file estimate precedes the exact header. The latter
        // can switch the type to text, and is not an eight-byte file payload.
        await socket.SendAsync(new byte[] { 3, 1, 0x80, 0, 0x5F, 0xA0, 4, 0 }, WebSocketMessageType.Binary, true, ct);
        if (gen1)
        {
            var json = Encoding.UTF8.GetString(Structure).Replace("504f94a12233", Gen1Serial)
                .Replace("Study", "Přízemí").PadRight(80000);
            await Send(fileKind, Encoding.UTF8.GetBytes(json), announced: textFrame ? json.Length : null, asText: textFrame);
        }
        else if (restart == "wrong serial")
        {
            await Send(0, Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Structure).Replace("504f94a12233", "aaaaaaaaaaaa")));
            await Assert.ThrowsAsync<InvalidDataException>(() => client);
            Assert.Equal(0, Volatile.Read(ref verified));
            return;
        }
        else await Send(0, Structure, announced: Structure.Length + 1);
        if (restart != null)
        {
            Assert.Equal("jdev/sys/reboot", await ReadLogin());
            Assert.Equal(1, Volatile.Read(ref verified));
            if (restart == "closed")
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                await Assert.ThrowsAsync<RestartUnconfirmedException>(() => client);
            }
            else if (restart == "refused")
            {
                await Respond("""{"LL":{"Code":403}}"""u8.ToArray());
                var error = await Assert.ThrowsAsync<InvalidDataException>(() => client);
                Assert.Contains("system-level web-service permission", error.Message);
            }
            else
            {
                await Respond("""{"LL":{"Code":200}}"""u8.ToArray());
                await client;
            }
            Assert.Null(catalog);
            Assert.Empty(received);
            return;
        }
        Assert.Equal("jdev/sps/enablebinstatusupdate", await Read());
        Assert.Equal(1, Volatile.Read(ref verified));
        if (shortBinary)
        {
            await Send(2, new byte[24], announced: 48);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => client);
            Assert.Contains("expected 48 bytes and received 24", error.Message);
            Assert.Null(catalog);
            Assert.Empty(received);
            return;
        }
        await Send(0, """{"LL":{"code":"200"}}"""u8.ToArray(), emptyEnd: true);
        var packet = new byte[48];
        Convert.FromHexString("78563412BC9AF0DE1122334455667788").CopyTo(packet, 0);
        BinaryPrimitives.WriteDoubleLittleEndian(packet.AsSpan(16), 1.25);
        await Send(2, packet, estimate: gen1, emptyEnd: true);
        if (poll)
        {
            string control = rawQuery.Command.Replace("jdev/", "dev/").Replace("/state", "");
            Assert.Equal(rawQuery.Command, await Read());
            await Send(0, JsonSerializer.SerializeToUtf8Bytes(new { LL = new { control, Code = 200, value = "1" } }));
            Assert.Equal(rawQuery.Command, await Read());
            await Send(0, JsonSerializer.SerializeToUtf8Bytes(new { LL = new { control, Code = 403 } }));
        }
        await socket.SendAsync(new byte[] { 3, 6, 0, 0, 0, 0, 0, 0 }, WebSocketMessageType.Binary, true, ct);
        await Send(2, packet[..16].Concat(new byte[8]).ToArray());
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
        await Assert.ThrowsAsync<IOException>(() => client);
        Assert.Equal(2, catalog!.Length);
        Assert.Equal(new double?[] { 1.25, 0 }, received);
        if (poll) Assert.Equal(new double?[] { 1, null }, polled);
    }
}
