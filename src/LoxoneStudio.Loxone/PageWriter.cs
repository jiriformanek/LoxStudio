using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

public sealed partial class NativeProject
{
    // Locate boundaries using the XML reader, including when a page contains
    // nested C elements or literal markup in comments or CDATA.
    internal NativeProject RewritePages(IReadOnlyDictionary<string, Action<XElement>> edits,
        IReadOnlyDictionary<string, Action<XElement>>? connectors = null,
        IReadOnlyDictionary<string, Action<XElement>>? devices = null)
    {
        int bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var text = Utf8.GetString(bytes, bom, bytes.Length - bom);
        var lines = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (text[i] is '\r' or '\n') lines.Add(i + 1);
        }
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null
        });
        var info = (IXmlLineInfo)reader;
        int Position() => lines[info.LineNumber - 1] + info.LinePosition - 1;
        using var result = new MemoryStream();
        result.Write(bytes, 0, bom);
        int cursor = 0, count = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.GetAttribute("U") is not { } id) continue;
            var changes = reader.Name switch
            {
                "C" when reader.GetAttribute("Type") == "Page" => edits,
                "C" => devices,
                "Co" => connectors,
                _ => null
            };
            if (changes == null || !changes.TryGetValue(id, out var edit)) continue;
            var tag = reader.Name;
            bool empty = reader.IsEmptyElement;
            int start = Position() - 1;
            XElement page;
            using (var subtree = reader.ReadSubtree())
                page = XElement.Load(subtree, LoadOptions.PreserveWhitespace);
            if ((!empty && reader.NodeType != XmlNodeType.EndElement) || reader.Name != tag || text[start] != '<')
                throw new InvalidDataException("Could not locate native element boundary.");
            int end = Position();
            // A self-closing connector can have a quoted attribute containing '>'.
            while (text[end] != '>')
            {
                if (text[end] is '\'' or '"') end = text.IndexOf(text[end], end + 1);
                end++;
            }
            end++;
            var before = new XElement(page);
            edit(page);
            count++;
            // Leave byte ranges for unchanged elements in the original UTF-8
            // stream, including vendor-specific quoting, whitespace and entities.
            if (XNode.DeepEquals(before, page)) continue;
            result.Write(Utf8.GetBytes(text[cursor..start]));
            using (var writer = XmlWriter.Create(result, new XmlWriterSettings
            {
                Encoding = Utf8, OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize
            }))
                page.WriteTo(writer);
            cursor = end;
        }
        if (count != edits.Count + (connectors?.Count ?? 0) + (devices?.Count ?? 0))
            throw new InvalidDataException("Missing target page, device or hardware connector.");
        result.Write(Utf8.GetBytes(text[cursor..]));
        var project = new NativeProject(result.ToArray());
        if (project.Index.Problems.Count != 0)
            throw new InvalidDataException("Native generation produced invalid references or connections.");
        return project;
    }
}
