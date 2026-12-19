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
    internal static readonly Regex ProgramName = new(@"\Asps_[0-9]+_([0-9]{14})[0-9]*\.(?:zip|loxcc)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly byte[] backup;
    internal string Name { get; }
    internal bool HasArchive => Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    internal NativeProject Project { get; }
    internal string Serial { get; }

    private MiniserverProgram(string name, byte[] bytes)
    {
        Name = name;
        backup = bytes;
        Project = NativeProject.Parse(HasArchive ? ProgramArchive.Extract(bytes) : ProgramArchive.Decode(bytes));
        if (Project.Index.FormatVersion != "285" || Project.Index.Problems.Count != 0)
            throw new InvalidDataException("The server project must use format 285 and have valid references.");
        Serial = Project.MiniserverSerial();
    }

    private static async Task<string> Latest(IProgramStore store, bool forUpload, CancellationToken token)
    {
        var files = await store.List("/prog", token);
        if (forUpload && files.Contains("sps_new.zip", StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("There is already a pending program. Resolve it before uploading.");
        var revisions = files.Select(name => ProgramName.Match(name))
            .Where(m => m.Success).OrderByDescending(m => m.Groups[1].Value, StringComparer.Ordinal).ToList();
        if (revisions.Count == 0)
        {
            int count = files.Count(name => name is not ("" or "." or ".."));
            if (count == 0)
                throw new InvalidDataException("FTP returned an empty /prog listing. Check whether this account can see the program files.");
            var examples = files.Where(name => Regex.IsMatch(name, @"\Asps[0-9_.-]{1,48}\.(zip|loxcc)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Take(2).ToArray();
            throw new InvalidDataException($"FTP returned {count} entries in /prog. Expected sps_<version>_<YYYYMMDDhhmmss>.zip or .LoxCC." +
                (examples.Length > 0 ? $" Found {string.Join(", ", examples)}." : " Check the program filenames in Loxone Config."));
        }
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

    internal bool CanUploadFrom(NativeProject? source)
    {
        try { return HasArchive && source != null && Project.SameInstallation(source); }
        catch (InvalidDataException) { return false; }
    }

    internal Upload Prepare(NativeProject source, SubgraphProgram program)
    {
        if (program.Security != null)
            throw new InvalidDataException("Export the project and compile it in Loxone Config to regenerate the Miniserver permission files before uploading.");
        if (!HasArchive)
            throw new InvalidDataException("Upload requires a current ZIP containing the program and its companion files.");
        if (!CanUploadFrom(source))
            throw new InvalidDataException("The server program belongs to a different project. Check the workspace and the Miniserver.");
        var desired = SubgraphCompiler.Compile(source, program).Project;
        var result = Matches(source) ? desired : Project.ApplyDeployment(source, desired, program);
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
