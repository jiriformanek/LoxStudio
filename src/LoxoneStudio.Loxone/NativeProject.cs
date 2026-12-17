using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

/// <summary>Immutable UTF-8 snapshot. Changes create a new, re-indexed snapshot.</summary>
public sealed partial class NativeProject
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] bytes;
    private readonly XElement root;
    public ProjectIndex Index { get; }
    private HardwareCatalog? hardware;
    public HardwareCatalog Hardware => hardware ??= new(root, Index);

    public static NativeProject Load(string path) => new(File.ReadAllBytes(path));
    public static NativeProject Parse(ReadOnlySpan<byte> data) => new(data.ToArray());

    private NativeProject(byte[] source)
    {
        bytes = source;
        using var stream = new MemoryStream(source, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        var doc = XDocument.Load(reader, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        if (doc.Root?.Name != "ControlList" ||
            (string?)doc.Root.Element("C")?.Attribute("Type") != "Document")
            throw new InvalidDataException("Expected a Loxone ControlList with a Document.");
        if (source.Contains((byte)0) ||
            doc.Declaration?.Encoding is { } encoding && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only UTF-8 Loxone projects are supported.");
        root = doc.Root;
        Index = new ProjectIndex(root);
    }

    public byte[] ToBytes() => (byte[])bytes.Clone();

    internal XElement CopyPage(string pageId) => new(root.Descendants("C").Single(e =>
        (string?)e.Attribute("Type") == "Page" && (string?)e.Attribute("U") == pageId));

    public void ExportNew(string path)
    {
        // CreateNew also protects the original when the target is an alias.
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
    }

    // The editor has already asked for overwrite confirmation. Keep backups and
    // command-line exports on the exclusive-create path above.
    internal void ExportCompiled(string path, string sourcePath)
    {
        string target = Path.GetFullPath(path);
        if (!Path.GetExtension(target).Equals(".Loxone", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .Loxone file for the compiled project.");
        if (target.Equals(Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This is the source project. Choose a separate .Loxone output so the Blueprint can be rebuilt.");

        // Finish the write on the destination volume before replacing a previous export.
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        try
        {
            ExportNew(temp);
            File.Move(temp, target, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public NativeProject RenamePages(IReadOnlyDictionary<string, string> titles)
    {
        if (Index.Problems.Count != 0)
            throw new InvalidOperationException("Resolve reference and connection errors before editing.");
        var requested = new Dictionary<string, string>(titles, StringComparer.OrdinalIgnoreCase);
        var edits = new List<(XAttribute Attribute, string Value)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in root.Descendants("C").Where(e => (string?)e.Attribute("Type") == "Page"))
        {
            var title = page.Attribute("Title");
            if (requested.Remove((string)page.Attribute("U")!, out var value))
            {
                if (title is null) throw new InvalidDataException("Page has no Title attribute.");
                if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
                    throw new ArgumentException("A page title must be nonempty and single-line.");
                if (title.Value != value) edits.Add((title, XmlConvert.VerifyXmlChars(value)));
            }
            else value = title?.Value;
            if (value != null && !names.Add(value))
                throw new ArgumentException("Duplicate page title.");
        }
        if (requested.Count != 0) throw new ArgumentException("Unknown page ID.");
        if (edits.Count == 0) return this;

        // Serializing an XML DOM would rewrite whitespace, attribute quoting,
        // line breaks and entities inside opaque device commands and scripts.
        int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        string text = Utf8.GetString(bytes, offset, bytes.Length - offset);
        var lines = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (text[i] is '\r' or '\n') lines.Add(i + 1);
        }

        using var output = new MemoryStream();
        output.Write(bytes, 0, offset);
        int cursor = 0;
        foreach (var (attribute, value) in edits)
        {
            var info = (IXmlLineInfo)attribute;
            int position = lines[info.LineNumber - 1] + info.LinePosition - 1;
            if (!text.AsSpan(position).StartsWith("Title", StringComparison.Ordinal))
                throw new InvalidDataException("Could not locate the native page title.");
            int start = text.IndexOfAny(['"', '\''], position) + 1;
            int end = text.IndexOf(text[start - 1], start);
            output.Write(Utf8.GetBytes(text[cursor..start]));
            string escaped = value.Replace("&", "&amp;").Replace("<", "&lt;")
                .Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
            output.Write(Utf8.GetBytes(escaped));
            cursor = end;
        }
        output.Write(Utf8.GetBytes(text[cursor..]));
        var result = new NativeProject(output.ToArray());
        foreach (var (id, name) in titles)
            if (result.Index.Objects[id].Title != name)
                throw new InvalidDataException("Page title verification failed.");
        return result;
    }
}
