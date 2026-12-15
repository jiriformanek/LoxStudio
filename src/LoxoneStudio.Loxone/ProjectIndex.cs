using System.Collections.Frozen;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// Loxone U values use a different grouping from System.Guid. Treat them as opaque.
public sealed record NativeObject(string Id, string Type, string Title, string? ParentId,
    string? PageId, string? ReferenceId);
public sealed record Connector(string Id, string ObjectId, string Key, string? DefaultValue);
public sealed record Connection(Connector Source, Connector Target);
public sealed record Problem(string Code, string ObjectId);

public sealed class ProjectIndex
{
    public string FormatVersion { get; }
    public string ConfigVersion { get; }
    public FrozenDictionary<string, NativeObject> Objects { get; }
    public FrozenDictionary<string, Connector> Connectors { get; }
    public IReadOnlyList<NativeObject> Pages { get; }
    public IReadOnlyList<Connection> Connections { get; }
    public IReadOnlyList<Problem> Problems { get; }
    public int CrossPageCount { get; }
    public int ReferenceCount { get; }

    internal ProjectIndex(XElement root)
    {
        FormatVersion = (string?)root.Attribute("Version") ?? "";
        ConfigVersion = (string?)root.Element("C")?.Attribute("ConfigVersion") ?? "";
        var objects = new Dictionary<string, NativeObject>(StringComparer.OrdinalIgnoreCase);
        var pins = new Dictionary<string, Connector>(StringComparer.OrdinalIgnoreCase);
        var pages = new List<NativeObject>();
        var problems = new List<Problem>();
        var pending = new List<(string Source, Connector Target)>();
        foreach (var node in root.Descendants("C"))
        {
            string id = Required(node, "U");
            string type = Required(node, "Type");
            var parent = node.Ancestors("C").FirstOrDefault();
            string? parentId = (string?)parent?.Attribute("U");
            var owner = parentId is null ? null : objects[parentId];
            string? page = owner?.Type == "Page" ? owner.Id : owner?.PageId;
            var item = new NativeObject(id, type, (string?)node.Attribute("Title") ?? "",
                parentId, page, (string?)node.Attribute("Ref"));
            if (!objects.TryAdd(id, item))
                throw new InvalidDataException("Duplicate native object ID.");
            if (type == "Page") pages.Add(item);

            foreach (var port in node.Elements("Co"))
            {
                var pin = new Connector(Required(port, "U"), id, Required(port, "K"),
                    (string?)port.Attribute("Def"));
                if (!pins.TryAdd(pin.Id, pin))
                    throw new InvalidDataException("Duplicate native connector ID.");
                int count = 0;
                foreach (var input in port.Elements("In"))
                {
                    pending.Add((Required(input, "Input"), pin));
                    count++;
                }
                if (port.Attribute("Nc") is { } nc &&
                    (!int.TryParse(nc.Value, out int declared) || declared != count))
                    problems.Add(new("ConnectionCountMismatch", id));
            }
        }

        foreach (var item in objects.Values)
        {
            if (item.ReferenceId is { } reference)
            {
                ReferenceCount++;
                if (!objects.ContainsKey(reference)) problems.Add(new("UnresolvedReference", item.Id));
            }
            else if (item.Type is "InputRef" or "OutputRef" or "OutputRefLM")
                problems.Add(new("MissingReference", item.Id));
        }

        // Resolve after indexing all pages. Forward references and multiple
        // sources connected to one input are both common.
        var links = new List<Connection>(pending.Count);
        foreach (var (sourceId, target) in pending)
        {
            if (!pins.TryGetValue(sourceId, out var source))
            {
                problems.Add(new("UnresolvedInput", target.ObjectId));
                continue;
            }
            links.Add(new(source, target));
            if (objects[source.ObjectId].PageId is { } from &&
                objects[target.ObjectId].PageId is { } to && from != to)
                CrossPageCount++;
        }
        Objects = objects.ToFrozenDictionary(objects.Comparer);
        Connectors = pins.ToFrozenDictionary(pins.Comparer);
        Pages = pages.AsReadOnly();
        Connections = links.AsReadOnly();
        Problems = problems.AsReadOnly();
    }

    private static string Required(XElement node, XName name) =>
        (string?)node.Attribute(name) is { Length: > 0 } value ? value :
        throw new InvalidDataException($"Missing {name} on native {node.Name}.");
}
