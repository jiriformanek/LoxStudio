using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class MiniserverTests
{
    private const string Latest = "sps_003_20261102093000.zip";
    private const string Pending = "/prog/sps_new.zip";
    private static readonly byte[] Xml = """
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="LoxLIVE" Serial="504F94112233" U="ms"/>
          <C Type="DigitalIn" U="switch"><Co K="Q" U="a"/></C>
          <C Type="Memory" U="memory"><Co K="Q" U="b"/></C>
          <C Type="Actor" U="lamp"/>
          <C Type="Page" Title="Test" U="page">
            <C Type="InputRef" Ref="switch" U="left">
              <Co K="I" U="li" Nc="1"><In Input="a"/></Co><Co K="Q" U="l"/>
            </C>
            <C Type="InputRef" Ref="memory" U="right">
              <Co K="I" U="ri" Nc="1"><In Input="b"/></Co><Co K="Q" U="r"/>
            </C>
            <C Type="OutputRef" Ref="lamp" U="result"><Co K="AI" U="o"/></C>
          </C>
        </C></ControlList>
        """u8.ToArray();

    private static byte[] Archive(byte[] xml, bool duplicate = false)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var stream = zip.CreateEntry("sps0.LoxCC", CompressionLevel.NoCompression).Open())
                stream.Write(ProgramArchive.Encode(xml));
            if (duplicate) zip.CreateEntry("SPS0.LOXCC");
            using (var emergency = zip.CreateEntry("Emergency.LoxCC").Open())
                emergency.Write([11, 12, 13]);
            using var side = zip.CreateEntry("permissions.bin").Open();
            side.Write([0, 7, 255]);
        }
        return buffer.ToArray();
    }

    [Fact]
    public void ReadsKnownCrcAndLiteralBlockAndRefusesDamagedData()
    {
        var block = Convert.FromHexString("EECCBBAA0A000000090000002639F4CB90313233343536373839");
        Assert.Equal("123456789"u8.ToArray(), ProgramArchive.Decode(block));
        foreach (var offset in new[] { 0, 4, 11, 12, 21 })
        {
            var broken = block.ToArray();
            broken[offset] ^= 128;
            Assert.Throws<InvalidDataException>(() => ProgramArchive.Decode(broken));
        }
        Assert.Throws<InvalidDataException>(() => ProgramArchive.Extract(Archive(Xml, true)));
    }

    [Fact]
    public void PrivateSampleRoundTrip()
    {
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE") is not { Length: > 0 } path) return;
        var project = NativeProject.Load(path);
        Assert.Equal(12, project.MiniserverSerial().Length);
        var compiled = SubgraphCompiler.Compile(project, SubgraphTests.Example("lighting")).Project.ToBytes();
        var staged = ProgramArchive.Replace(Archive(project.ToBytes()), compiled);
        Assert.True(ProgramArchive.Extract(staged).AsSpan().SequenceEqual(compiled));
    }

    private sealed class Store : IProgramStore
    {
        internal readonly Dictionary<string, byte[]> Files = new()
        {
            ["/prog/" + Latest] = Archive(Xml),
            ["/prog/sps_099_20250102093000.zip"] = []
        };
        internal Action<string>? OnWrite;
        public Task<string[]> List(string directory, CancellationToken token) =>
            Task.FromResult(Files.Keys.Where(p => p.StartsWith(directory + "/")).Select(p => p.Split('/')[^1]).ToArray());
        public Task<byte[]> Read(string path, CancellationToken token) => Task.FromResult(Files[path].ToArray());
        public Task Write(string path, byte[] bytes, CancellationToken token)
        {
            Files.Add(path, bytes.ToArray());
            OnWrite?.Invoke(path);
            return Task.CompletedTask;
        }
        public Task Rename(string from, string to, CancellationToken token)
        {
            Files.Add(to, Files[from]);
            Files.Remove(from);
            Files[to][0]++; // Simulate corruption after the temporary file passed verification.
            return Task.CompletedTask;
        }
        public Task Delete(string path, CancellationToken token)
        {
            Assert.EndsWith(".tmp", path);
            Files.Remove(path);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ReuploadsFromOriginalWorkspaceAndPreservesUneditedServerData()
    {
        var source = NativeProject.Parse(Xml);
        var program = SubgraphTests.Example();
        var first = SubgraphCompiler.Compile(source, program).Project;
        var running = XDocument.Parse(Encoding.UTF8.GetString(first.ToBytes()), LoadOptions.PreserveWhitespace);
        running.Root!.Element("C")!.Add(new XElement("C", new XAttribute("Type", "Page"),
            new XAttribute("U", "serverPage"), new XAttribute("Title", "Server-only page")),
            new XElement("C", new XAttribute("Type", "DigitalIn"), new XAttribute("U", "serverDevice")));
        var server = NativeProject.Parse(Encoding.UTF8.GetBytes(running.ToString(SaveOptions.DisableFormatting)));
        var store = new Store();
        store.Files["/prog/" + Latest] = Archive(server.ToBytes());
        var snapshot = await MiniserverProgram.Download(store, default);
        Assert.False(snapshot.Matches(source));
        Assert.True(snapshot.CanUploadFrom(source));
        Assert.False(snapshot.CanUploadFrom(NativeProject.Parse(Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(Xml).Replace("U=\"root\"", "U=\"other\"")))));

        program.Instances.Single().Args["hold"] = JsonSerializer.SerializeToElement(2.5m);
        var desired = SubgraphCompiler.Compile(source, program).Project;
        var upload = snapshot.Prepare(source, program);
        Assert.True(XNode.DeepEquals(desired.CopyPage("page"), upload.Compiled.CopyPage("page")));
        Assert.Equal(server.Index.Objects["serverDevice"], upload.Compiled.Index.Objects["serverDevice"]);
        Assert.True(XNode.DeepEquals(server.CopyPage("serverPage"), upload.Compiled.CopyPage("serverPage")));
        Assert.Empty(upload.Compiled.Index.Problems);
        Assert.All(server.CompareTo(upload.Compiled), c => Assert.Equal("Test", c.Page));
    }

    [Theory]
    [InlineData("drift")]
    [InlineData("corrupt")]
    [InlineData("pending")]
    [InlineData("competingUpload")]
    [InlineData("failedReadback")]
    [InlineData("custom")]
    [InlineData("newer")]
    [InlineData("newerStandalone")]
    [InlineData("existingBackup")]
    public async Task RefusesUnsafeWrites(string scenario)
    {
        var store = new Store();
        var snapshot = await MiniserverProgram.Download(store, default);
        var program = SubgraphTests.Example();
        var different = snapshot.Project.RenamePages(new Dictionary<string, string> { ["page"] = "Other" });
        Assert.Throws<InvalidDataException>(() => snapshot.Prepare(different, program));
        var upload = snapshot.Prepare(snapshot.Project, program);
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.zip");
        bool wrote = false;
        store.OnWrite = path =>
        {
            wrote = true;
            if (scenario == "corrupt") store.Files[path][0]++;
            if (scenario == "drift") store.Files["/prog/" + Latest][0]++;
            if (scenario == "competingUpload") store.Files.Add(Pending, [42]);
        };
        if (scenario == "pending") store.Files.Add(Pending, [42]);
        if (scenario == "custom") store.Files.Add("/sys/custom/edit.LoxCC", []);
        if (scenario == "newer") store.Files.Add("/prog/sps_004_20261201000000.zip", []);
        if (scenario == "newerStandalone") store.Files.Add("/prog/sps_004_20261201000000.LoxCC", []);
        try
        {
            if (scenario == "existingBackup")
            {
                File.WriteAllText(file, "keep");
                await Assert.ThrowsAsync<IOException>(() => upload.Stage(store, file, default));
                Assert.Equal("keep", File.ReadAllText(file));
            }
            else await Assert.ThrowsAsync<InvalidDataException>(() => upload.Stage(store, file, default));
            Assert.Equal(scenario is "drift" or "corrupt" or "competingUpload" or "failedReadback", wrote);
            Assert.Equal(scenario == "failedReadback", upload.RenameAttempted);
            Assert.DoesNotContain(store.Files.Keys, p => p.EndsWith(".tmp"));
            if (scenario is "pending" or "competingUpload") Assert.Equal(new byte[] { 42 }, store.Files[Pending]);
            else if (scenario == "failedReadback") Assert.True(store.Files.ContainsKey(Pending));
            else Assert.False(store.Files.ContainsKey(Pending));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task RejectsUnsafeConnectionFieldsBeforeContact()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => MiniserverFtp.Resolve("ftp://user@host", 21, "a", "b", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => MiniserverFtp.Resolve("localhost", 21, "a", "b\r\n", default));
    }

    [Fact]
    public async Task LoadsNewestStandaloneProgramWithoutReusingAnOlderZipForUpload()
    {
        var store = new Store();
        const string name = "sps_0288_20261215223723.LoxCC";
        store.Files["/prog/" + name] = ProgramArchive.Encode(Xml);
        store.Files["/prog/Emergency.LoxCC"] = [];
        var snapshot = await MiniserverProgram.Download(store, default);
        Assert.Equal(name, snapshot.Name);
        Assert.True(snapshot.Matches(NativeProject.Parse(Xml)));
        Assert.False(snapshot.HasArchive);
        Assert.Throws<InvalidDataException>(() => snapshot.Prepare(snapshot.Project, SubgraphTests.Example()));

        store.Files["/prog/" + name][12] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => MiniserverProgram.Download(store, default));
        store.Files["/prog/sps_289_20261215223723.zip"] = Archive(Xml);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => MiniserverProgram.Download(store, default));
        Assert.Contains("Multiple programs", error.Message);
    }

    [Fact]
    public async Task DistinguishesEmptyAndUnsupportedListingsWithoutShowingPrivateNames()
    {
        var store = new Store();
        store.Files.Clear();
        var empty = await Assert.ThrowsAsync<InvalidDataException>(() => MiniserverProgram.Download(store, default));
        Assert.Contains("empty /prog", empty.Message);
        store.Files["/prog/private.zip"] = [];
        store.Files["/prog/sps_123_20261215.zip"] = [];
        store.Files[Pending] = [];
        var unknown = await Assert.ThrowsAsync<InvalidDataException>(() => MiniserverProgram.Download(store, default));
        Assert.Contains("3 entries", unknown.Message);
        Assert.Contains("sps_123_20261215.zip", unknown.Message);
        Assert.DoesNotContain("private", unknown.Message);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("details")]
    [InlineData("unsupported")]
    [InlineData("pending")]
    [InlineData("denied")]
    public async Task ReadsDetailedFtpListingsAndProtectsPendingPrograms(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var files = new Store().Files;
        var server = Serve(listener, files, timeout.Token, mode);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using (var client = await MiniserverFtp.Open(IPAddress.Loopback, port, "test", "dummy", timeout.Token))
        {
            var snapshot = await MiniserverProgram.Download(client, timeout.Token);
            Assert.Equal(Latest, snapshot.Name);
            Assert.True(snapshot.HasArchive);
            if (mode is "pending" or "denied")
            {
                var upload = snapshot.Prepare(snapshot.Project, SubgraphTests.Example());
                var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.zip");
                if (mode == "denied")
                    await Assert.ThrowsAsync<FluentFTP.Exceptions.FtpCommandException>(() => upload.Stage(client, path, timeout.Token));
                else
                {
                    var error = await Assert.ThrowsAsync<InvalidDataException>(() => upload.Stage(client, path, timeout.Token));
                    Assert.Contains("pending program", error.Message);
                }
                Assert.False(File.Exists(path));
            }
        }
        await server;
    }

    [Fact]
    public async Task StagesVerifiedProgramOverLoopbackFtp()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var files = new Store().Files;
        var server = Serve(listener, files, timeout.Token);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.zip");
        try
        {
            await using (var client = await MiniserverFtp.Open(IPAddress.Loopback, port, "test", "dummy", timeout.Token))
            {
                var snapshot = await MiniserverProgram.Download(client, timeout.Token);
                Assert.Equal(Latest, snapshot.Name);
                var upload = snapshot.Prepare(NativeProject.Parse(Xml), SubgraphTests.Example());
                await upload.Stage(client, path, timeout.Token);
            }
            await server;
            Assert.Equal(files["/prog/" + Latest], File.ReadAllBytes(path));
            Assert.Equal(3, files.Count);
            var expected = SubgraphCompiler.Compile(NativeProject.Parse(Xml), SubgraphTests.Example());
            Assert.Equal(expected.Project.ToBytes(), ProgramArchive.Extract(files[Pending]));
            using var zip = new ZipArchive(new MemoryStream(files[Pending]));
            using var emergency = zip.GetEntry("Emergency.LoxCC")!.Open();
            var other = new byte[3];
            emergency.ReadExactly(other);
            Assert.Equal(new byte[] { 11, 12, 13 }, other);
            using var side = zip.GetEntry("permissions.bin")!.Open();
            using var content = new MemoryStream();
            side.CopyTo(content);
            Assert.Equal(new byte[] { 0, 7, 255 }, content.ToArray());
        }
        finally { File.Delete(path); }
    }

    private static async Task Serve(TcpListener server, Dictionary<string, byte[]> files, CancellationToken token,
        string mode = "names")
    {
        using var client = await server.AcceptTcpClientAsync(token);
        using var control = client.GetStream();
        using var reader = new StreamReader(control);
        using var writer = new StreamWriter(control, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        using var passive = new TcpListener(IPAddress.Loopback, 0);
        passive.Start();
        int port = ((IPEndPoint)passive.LocalEndpoint).Port;
        string? from = null;
        await writer.WriteLineAsync("220 Test FTP");
        while (await reader.ReadLineAsync(token) is string line)
        {
            var parts = line.Split(' ', 2);
            string arg = parts.Length == 2 ? parts[1] : "";
            string response = parts[0] switch
            {
                "USER" when arg == "test" => "331 Password",
                "PASS" when arg == "dummy" => "230 OK",
                "SYST" => "215 UNIX",
                "PWD" => "257 \"/\"",
                "TYPE" => "200 OK",
                "PASV" => $"227 Passive (127,0,0,1,{port / 256},{port % 256})",
                "RNFR" => "350 Continue",
                "RNTO" => "250 OK",
                "QUIT" => "221 Bye",
                _ => "502 Unsupported"
            };
            if (parts[0] == "NLST" && arg == "/sys/custom" && mode == "denied")
            {
                using var refused = await passive.AcceptTcpClientAsync(token);
                response = "550 Permission denied";
            }
            else if (parts[0] == "NLST" && arg == "/prog" && mode == "unsupported")
            {
                using var refused = await passive.AcceptTcpClientAsync(token);
                response = "502 Unsupported";
            }
            else if (parts[0] is "NLST" or "LIST" or "RETR" or "STOR")
            {
                await writer.WriteLineAsync("150 Opening data connection");
                using var data = await passive.AcceptTcpClientAsync(token);
                using var stream = data.GetStream();
                if (parts[0] is "NLST" or "LIST")
                {
                    var paths = files.Keys.Where(p => p.StartsWith(arg + "/"));
                    IEnumerable<string> names = paths.Select(p => p + "\r\n");
                    if (arg == "/sys" && mode == "denied") names = ["drwxr-xr-x 1 0 0 0 Nov 02 09:30 custom\r\n"];
                    if (arg == "/prog")
                    {
                        if (parts[0] == "LIST" || mode == "details")
                            names = paths.Select(p => $"-rw-r--r-- 1 0 0 2048 Nov 02 09:30 {Path.GetFileName(p)}\r\n");
                        else if (mode == "empty") names = [];
                        else if (mode == "pending") names = ["\\prog\\SPS_NEW.ZIP\r\n"];
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(string.Concat(names)), token);
                }
                else if (parts[0] == "RETR") await stream.WriteAsync(files[arg], token);
                else
                {
                    Assert.EndsWith(".tmp", arg);
                    using var bytes = new MemoryStream();
                    await stream.CopyToAsync(bytes, token);
                    files.Add(arg, bytes.ToArray());
                }
                response = "226 Complete";
            }
            if (parts[0] == "RNFR") from = arg;
            if (parts[0] == "RNTO")
            {
                files.Add(arg, files[from!]);
                files.Remove(from!);
            }
            await writer.WriteLineAsync(response);
            if (parts[0] == "QUIT") return;
        }
    }
}
