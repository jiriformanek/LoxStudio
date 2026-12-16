using System.Text.RegularExpressions;

namespace LoxoneStudio.Loxone;

public sealed partial class NativeProject
{
    internal string MiniserverSerial()
    {
        var devices = root.Descendants("C").Where(c => (string?)c.Attribute("Type") == "LoxLIVE").ToArray();
        if (devices.Length != 1 || (string?)devices[0].Attribute("Serial") is not string serial ||
            !Regex.IsMatch(serial, @"\A[0-9a-fA-F]{12}\z") || serial == "000000000000")
            throw new InvalidDataException("A single configured Miniserver with a serial number is required.");
        return serial;
    }
}

internal sealed class MiniserverProgram
{
    private const string Pending = "/prog/sps_new.zip";
    private readonly byte[] backup;
    internal string Name { get; }
    internal NativeProject Project { get; }
    internal string Serial { get; }

    private MiniserverProgram(string name, byte[] bytes)
    {
        Name = name;
        backup = bytes;
        Project = NativeProject.Parse(ProgramArchive.Extract(bytes));
        if (Project.Index.FormatVersion != "285" || Project.Index.Problems.Count != 0)
            throw new InvalidDataException("The server project must use format 285 and have valid references.");
        Serial = Project.MiniserverSerial();
    }

    private static async Task<string> Latest(IProgramStore store, bool forUpload, CancellationToken token)
    {
        var files = await store.List("/prog", token);
        if (forUpload && files.Contains("sps_new.zip", StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("There is already a pending program. Resolve it before uploading.");
        var revisions = files.Select(name => Regex.Match(name, @"\Asps_[0-9]+_([0-9]{14})\.zip\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Where(m => m.Success).OrderByDescending(m => m.Groups[1].Value, StringComparer.Ordinal).ToList();
        if (revisions.Count == 0) throw new InvalidDataException("No dated program backup found in /prog.");
        if (revisions.Count > 1 && revisions[0].Groups[1].Value == revisions[1].Groups[1].Value)
            throw new InvalidDataException("Multiple programs have the latest timestamp. Check in Config.");
        return revisions[0].Value;
    }

    internal static async Task<MiniserverProgram> Download(IProgramStore store, CancellationToken token)
    {
        var name = await Latest(store, false, token);
        return new(name, await store.Read("/prog/" + name, token));
    }

    internal bool Matches(NativeProject? source) =>
        source != null && Project.ToBytes().AsSpan().SequenceEqual(source.ToBytes());

    internal Upload Prepare(NativeProject source, SubgraphProgram program)
    {
        if (!Matches(source))
            throw new InvalidDataException("Load the server copy and review the bindings before uploading.");
        var result = SubgraphCompiler.Compile(Project, program).Project;
        var compiled = result.ToBytes();
        if (compiled.AsSpan().SequenceEqual(Project.ToBytes()))
            throw new InvalidDataException("The server already has this program.");
        return new(this, ProgramArchive.Replace(backup, compiled)) { Compiled = result };
    }

    private async Task CheckUnchanged(IProgramStore store, CancellationToken token)
    {
        var custom = await store.List("/sys/custom", token);
        if (custom.Any(name => name is not ("." or ".." or "")))
            throw new InvalidDataException("The Miniserver has app changes. Merge them in Loxone Config first.");
        // Check the pending name as close to the rename as FTP allows.
        if (!(await store.Read("/prog/" + Name, token)).AsSpan().SequenceEqual(backup) ||
            await Latest(store, true, token) != Name)
            throw new InvalidDataException("The server program changed. Reconnect and review the new version.");
    }

    internal sealed class Upload(MiniserverProgram snapshot, byte[] payload)
    {
        internal required NativeProject Compiled { get; init; }
        internal bool RenameAttempted { get; private set; }

        internal async Task Stage(IProgramStore store, string backupPath, CancellationToken token)
        {
            await snapshot.CheckUnchanged(store, token);
            using var file = new FileStream(backupPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            file.Write(snapshot.backup);
            file.Flush(flushToDisk: true);
            file.Position = 0;
            var saved = new byte[snapshot.backup.Length];
            file.ReadExactly(saved);
            if (!saved.AsSpan().SequenceEqual(snapshot.backup))
                throw new IOException("Could not verify the local backup.");

            string temp = $"/prog/studio_{Guid.NewGuid():N}.tmp";
            bool renamed = false;
            token.ThrowIfCancellationRequested();
            try
            {
                await store.Write(temp, payload, token);
                if (!(await store.Read(temp, token)).AsSpan().SequenceEqual(payload))
                    throw new InvalidDataException("The temporary upload failed verification.");
                await snapshot.CheckUnchanged(store, token);
                token.ThrowIfCancellationRequested();
                RenameAttempted = true;
                await store.Rename(temp, Pending, token);
                renamed = true;
                if (!(await store.Read(Pending, token)).AsSpan().SequenceEqual(payload))
                    throw new InvalidDataException("The staged ZIP differs from the verified upload.");
            }
            finally
            {
                if (!renamed)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await store.Delete(temp, cleanup.Token); }
                    catch (Exception) { /* Connection lost. Only the unique .tmp may need cleanup. */ }
                }
            }
        }
    }
}
