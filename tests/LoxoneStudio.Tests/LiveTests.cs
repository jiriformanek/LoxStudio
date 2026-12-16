using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class LiveTests
{
    private const string Serial = "504F94112233";
    private const string Uuid = "12345678-9abc-def0-1122334455667788";
    private static readonly Guid Id = new("12345678-9abc-def0-1122-334455667788");
    private static readonly byte[] Structure = """
        {"msInfo":{"serialNr":"504f94112233"},"rooms":{"r":{"name":"Study"}},
         "controls":{"c":{"room":"r","name":"Desk","states":{"active":"12345678-9abc-def0-1122334455667788"},
           "subControls":{"s":{"name":"Lamp","states":{"levels":["11111111-2222-3333-4444555566667777"]}}}}}}
        """u8.ToArray();

    [Fact]
    public void CatalogChecksSerialAndIncludesSubcontrols()
    {
        Assert.Throws<InvalidDataException>(() => LiveStates.Catalog(Structure, "AAAAAAAAAAAA"));
        var states = LiveStates.Catalog(Structure, Serial);
        Assert.Equal(2, states.Length);
        Assert.Equal(Uuid, states.Single(s => s.Name == "Study / Desk · active").Uuid);
        Assert.Contains(states, s => s.Name == "Study / Desk / Lamp · levels[0]");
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

    [Fact]
    public async Task SecureLoopbackSignInSubscriptionAndUpdates()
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
        LiveState[]? catalog = null;
        var client = LiveConnection.Run("127.0.0.1", port, cert.GetCertHashString(HashAlgorithmName.SHA256),
            "test user", "private", "123456", Serial, states => catalog = states,
            values => { Assert.Single(values); received.Add(values[Id].Number); }, ct);

        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var tls = new SslStream(peer.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, ct);
        using var reader = new StreamReader(tls);
        Assert.Equal("GET /ws/rfc6455 HTTP/1.1", await reader.ReadLineAsync(ct));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
        {
            var fields = line.Split(':', 2);
            headers[fields[0]] = fields[1].Trim();
        }
        Assert.Equal("remotecontrol", headers["Sec-WebSocket-Protocol"]);
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(
            headers["Sec-WebSocket-Key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Protocol: remotecontrol\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\n\r\n"), ct);
        using var socket = WebSocket.CreateFromStream(tls, true, "remotecontrol", Timeout.InfiniteTimeSpan);
        async Task<string> Read()
        {
            var buffer = new byte[1024];
            var part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            Assert.True(part.EndOfMessage);
            return Encoding.UTF8.GetString(buffer, 0, part.Count);
        }
        async Task Send(int kind, byte[] bytes)
        {
            byte[] header = [3, (byte)kind, 0, 0, 0, 0, 0, 0];
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), bytes.Length);
            await socket.SendAsync(header, WebSocketMessageType.Binary, true, ct);
            var type = kind == 0 ? WebSocketMessageType.Text : WebSocketMessageType.Binary;
            await socket.SendAsync(bytes.AsMemory(0, 3), type, false, ct);
            await socket.SendAsync(bytes.AsMemory(3), type, true, ct);
        }
        Assert.Equal("jdev/sys/getkey2/test%20user", await Read());
        await Send(0, """{"LL":{"Code":200,"value":{"key":"0a0b","salt":"salt","hashAlg":"SHA256"}}}"""u8.ToArray());
        var signIn = await Read();
        var pw = Convert.ToHexString(SHA256.HashData("private:salt"u8));
        string Hash(string value) => Convert.ToHexStringLower(HMACSHA256.HashData(new byte[] { 10, 11 }, Encoding.UTF8.GetBytes(value)));
        Assert.StartsWith($"jdev/sys/getjwt/{Hash("test user:" + pw)}/test%20user/2/", signIn);
        Assert.EndsWith("/LoxoneStudio?otp=" + Hash("123456"), signIn);
        await Send(0, """{"LL":{"code":"200","value":{"token":"session"}}}"""u8.ToArray());
        Assert.Equal("data/LoxAPP3.json", await Read());
        await socket.SendAsync(new byte[] { 3, 0, 1, 0, 255, 0, 0, 0 }, WebSocketMessageType.Binary, true, ct);
        await Send(0, Structure);
        Assert.Equal("jdev/sps/enablebinstatusupdate", await Read());
        await Send(0, """{"LL":{"code":"200"}}"""u8.ToArray());
        var packet = new byte[48];
        Convert.FromHexString("78563412BC9AF0DE1122334455667788").CopyTo(packet, 0);
        BinaryPrimitives.WriteDoubleLittleEndian(packet.AsSpan(16), 1.25);
        await Send(2, packet);
        await socket.SendAsync(new byte[] { 3, 6, 0, 0, 0, 0, 0, 0 }, WebSocketMessageType.Binary, true, ct);
        await Send(2, packet[..16].Concat(new byte[8]).ToArray());
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
        await Assert.ThrowsAsync<IOException>(() => client);
        Assert.Equal(2, catalog!.Length);
        Assert.Equal(new double?[] { 1.25, 0 }, received);
    }
}
