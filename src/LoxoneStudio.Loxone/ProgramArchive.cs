using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text.RegularExpressions;
using K4os.Compression.LZ4;

namespace LoxoneStudio.Loxone;

// A single-server backup is a ZIP containing an LZ4 block with a LoxCC header.
// See https://github.com/discostu105/loxli/blob/main/crates/loxone-config/src/archive.rs
internal static class ProgramArchive
{
    internal const int MaxArchive = 32 * 1024 * 1024;
    private const int MaxXml = 5 * 1024 * 1024;
    private const uint Magic = 0xaabbccee;

    internal static byte[] Encode(byte[] xml)
    {
        if (xml.Length is 0 or > MaxXml)
            throw new InvalidDataException("A Miniserver project must be between 1 byte and 5 MiB.");
        var data = new byte[16 + LZ4Codec.MaximumOutputSize(xml.Length)];
        int length = LZ4Codec.Encode(xml, data.AsSpan(16), LZ4Level.L09_HC);
        if (length <= 0) throw new InvalidDataException("Could not compress the program.");
        BinaryPrimitives.WriteUInt32LittleEndian(data, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), xml.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), Crc32.HashToUInt32(xml));
        return data[..(16 + length)];
    }

    internal static byte[] Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length <= 16 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic ||
            BinaryPrimitives.ReadInt32LittleEndian(data[4..]) != data.Length - 16 ||
            BinaryPrimitives.ReadInt32LittleEndian(data[8..]) is <= 0 or > MaxXml)
            throw new InvalidDataException("Invalid or oversized LoxCC program header.");
        var xml = new byte[BinaryPrimitives.ReadInt32LittleEndian(data[8..])];
        if (LZ4Codec.Decode(data[16..], xml) != xml.Length ||
            Crc32.HashToUInt32(xml) != BinaryPrimitives.ReadUInt32LittleEndian(data[12..]))
            throw new InvalidDataException("The LoxCC program is damaged or uses an unsupported encoding.");
        return xml;
    }

    private static ZipArchiveEntry Program(ZipArchive zip)
    {
        var entries = zip.Entries.Where(e => Regex.IsMatch(e.Name, @"\Asps[0-9]+\.loxcc\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToList();
        if (entries.Count != 1 || !entries[0].FullName.Equals("sps0.LoxCC", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a single Miniserver program named sps0.LoxCC.");
        return entries[0];
    }

    internal static byte[] Extract(byte[] archive)
    {
        if (archive.Length > MaxArchive) throw new InvalidDataException("The backup exceeds 32 MiB.");
        using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
        var program = Program(zip);
        long remaining = 2 * MaxArchive;
        byte[]? result = null;
        // Check companion files too. Never unpack server-supplied paths to disk.
        foreach (var entry in zip.Entries)
        {
            if (entry.Length > remaining || entry.Length < 0)
                throw new InvalidDataException("The expanded backup exceeds 64 MiB.");
            remaining -= entry.Length;
            using var stream = entry.Open();
            var bytes = new byte[entry.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || Crc32.HashToUInt32(bytes) != entry.Crc32)
                throw new InvalidDataException("The backup failed its ZIP checksum.");
            if (entry == program) result = Decode(bytes);
        }
        return result!;
    }

    internal static byte[] Replace(byte[] verifiedBackup, byte[] xml)
    {
        var block = Encode(xml);
        using var buffer = new MemoryStream();
        buffer.Write(verifiedBackup);
        buffer.Position = 0;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = Program(zip);
            entry.LastWriteTime = DateTimeOffset.Now;
            using var stream = entry.Open();
            stream.SetLength(0);
            stream.Write(block);
        }
        var upload = buffer.ToArray();
        if (!Extract(upload).AsSpan().SequenceEqual(xml))
            throw new InvalidDataException("Compiled program failed archive verification.");
        return upload;
    }
}
