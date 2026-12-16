using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

public sealed record HardwareChannel(string Id, string Type, string Title, bool Input, bool Analog,
    string? LinkType, string? First, string? Second)
{
    public bool Virtual => Type.StartsWith("Virtual", StringComparison.Ordinal);
}

public sealed record HardwareChoice(HardwareChannel Channel, Binding Binding, bool Local,
    bool Selected, string? Unavailable);

/// <summary>Device and reference identities only. Commands, URLs and credentials stay in the source XML.</summary>
public sealed class HardwareCatalog
{
    // Format 285: LinkRefType and device connector keys driving InputRef.AI/I.
    // OutputRef.AQ instead drives the device's I connector.
    private static readonly Dictionary<string, (string Link, string First, string? Second)> Inputs = new()
    {
        ["DigitalIn"] = ("55", "Q", "Qe"), ["VoltageIn"] = ("51", "AQ", "Q"),
        ["TreeSensor"] = ("182", "Q", "Qe"), ["TreeAsensor"] = ("183", "AQ", "Q"),
        ["VirtualIn"] = ("71", "Q", "Qm"), ["VirtualHttpInCmd"] = ("87", "AQ", "Q"),
        ["Lox1wireAsensor"] = ("103", "AQ", "Q"), ["ModbusASensor"] = ("153", "Q", "Qe"),
        ["Lox485sensor"] = ("111", "AQ", "Q"), ["Memory"] = ("320", "AQ", null)
    };
    private static readonly Dictionary<string, string> Outputs = new()
    {
        ["Actor"] = "63", ["VirtualOutCmd"] = "74", ["ModbusActor"] = "155",
        ["ModbusAActor"] = "156", ["TreeAactor"] = "185", ["Lox485actor"] = "114"
    };

    private readonly ProjectIndex index;
    private readonly ILookup<string, NativeObject> references;
    private readonly ILookup<string, Connector> ports;
    private readonly ILookup<string, Connection> incoming;
    private readonly ILookup<string, Connection> outgoing;
    private readonly Dictionary<string, HardwareChannel> channels = [];
    public IReadOnlyCollection<HardwareChannel> Channels => channels.Values;

    internal HardwareCatalog(XElement root, ProjectIndex index)
    {
        this.index = index;
        references = index.Objects.Values.Where(o => o.Type is "InputRef" or "OutputRef" && o.ReferenceId != null)
            .ToLookup(o => o.ReferenceId!, StringComparer.OrdinalIgnoreCase);
        ports = index.Connectors.Values.ToLookup(o => o.ObjectId);
        incoming = index.Connections.ToLookup(c => c.Target.Id);
        outgoing = index.Connections.ToLookup(c => c.Source.Id);
        var analogRefs = root.Descendants("C").Where(e =>
            (string?)e.Attribute("Type") is "InputRef" or "OutputRef" && (string?)e.Attribute("Analog") == "true")
            .Select(e => (string?)e.Attribute("Ref")).OfType<string>().ToHashSet();
        foreach (var e in root.Descendants("C"))
        {
            var obj = index.Objects[(string)e.Attribute("U")!];
            if (obj.Type is "InputRef" or "OutputRef" || (string?)e.Attribute("Text") == "true" ||
                obj.Type == "Memory" && (string?)e.Attribute("Tp") == "2") continue;
            bool input = Inputs.TryGetValue(obj.Type, out var spec);
            bool output = Outputs.TryGetValue(obj.Type, out var link);
            bool analog = analogRefs.Contains(obj.Id) || (string?)e.Attribute("Analog") == "true" || obj.Type is "ModbusAActor" or "TreeAactor" or "VoltageOut"
                || obj.Type == "Memory" && (string?)e.Attribute("Tp") == "1";
            string? first = null, second = null;
            if (input)
            {
                link = spec.Link;
                first = Port(obj.Id, spec.First)?.Id;
                if (spec.Second != null) second = Port(obj.Id, spec.Second)?.Id;
            }
            else if (output) first = Port(obj.Id, "I")?.Id;
            else if (obj.Type is not ("TreeActor" or "VoltageOut"))
            {
                // Other device families can use their existing Config references.
                if (!references.Contains(obj.Id)) continue;
                input = references[obj.Id].First().Type == "InputRef";
            }
            channels.Add(obj.Id, new(obj.Id, obj.Type, obj.Title, input, analog, link, first, second));
        }
    }

    internal Connector? Port(string id, string key) => ports[id].FirstOrDefault(p => p.Key == key);
    internal IEnumerable<Connection> Drivers(string pin) => incoming[pin];
    internal IEnumerable<Connection> Consumers(string pin) => outgoing[pin];
    internal HardwareChannel Channel(string id, bool input, string type) =>
        channels.TryGetValue(id, out var c) && c.Input == input && c.Type == type ? c :
        throw new InvalidDataException($"Missing or incompatible {type} device. Select a binding from this project.");

    internal NativeObject? Slot(string pageId, bool input, Binding? binding)
    {
        if (binding == null) return null;
        string type = input ? "InputRef" : "OutputRef";
        if (binding.Id != null)
            return index.Objects.TryGetValue(binding.Id, out var slot) && slot.ParentId == pageId && slot.Type == type
                ? slot : null;
        var matches = index.Objects.Values.Where(o => o.ParentId == pageId && o.Type == type &&
            o.ReferenceId != null && (binding.DeviceId != null ? o.ReferenceId == binding.DeviceId :
                index.Objects[o.ReferenceId].Type == binding.Type)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public IReadOnlyList<HardwareChoice> Choices(string pageTitle, bool input, Binding? current)
    {
        var pages = index.Pages.Where(p => p.Title == pageTitle).ToArray();
        if (pages.Length != 1) throw new InvalidDataException($"Select a unique Config page for '{pageTitle}'.");
        string page = pages[0].Id;
        var slot = Slot(page, input, current);
        var result = new List<HardwareChoice>();
        foreach (var channel in channels.Values.Where(c => c.Input == input))
        {
            var local = references[channel.Id].Where(r => r.ParentId == page &&
                r.Type == (input ? "InputRef" : "OutputRef")).ToArray();
            if (local.Length == 0 && channel.LinkType == null && channel.Type is not ("TreeActor" or "VoltageOut")) continue;
            if (slot != null || local.Length == 0) Add(slot);
            else foreach (var reference in local) Add(reference);

            void Add(NativeObject? target)
            {
                bool same = target?.ReferenceId == channel.Id;
                bool selected = current != null && current.Type == channel.Type &&
                    (current.DeviceId != null ? current.DeviceId == channel.Id &&
                        (current.Id == null || current.Id == target?.Id) : slot != null && same);
                string? reason = null;
                if (!same)
                {
                    if (channel.LinkType == null || channel.First == null) reason = "Requires a Config reference";
                    else if (!input && (references.Contains(channel.Id) || incoming.Contains(channel.First)))
                        reason = "Already assigned";
                }
                string pin = input ? "AQ" : "AI";
                if (same)
                {
                    if (input && (Port(target!.Id, "AQ") == null ||
                        Port(target.Id, "Q") is { } q && outgoing.Contains(q.Id))) pin = "Q";
                    if (!input && Port(target!.Id, "AI") == null) pin = "I";
                }
                if (selected) pin = current!.Pin;
                if (same && Port(target!.Id, pin) == null) reason = "Missing connector";
                var binding = new Binding(channel.Type, pin, target?.Id, channel.Id);
                result.Add(new(channel, binding, local.Length > 0, selected, reason));
            }
        }
        return result.OrderByDescending(c => c.Selected).ThenBy(c => c.Unavailable != null)
            .ThenByDescending(c => c.Local).ThenBy(c => c.Channel.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Channel.Id).ToArray();
    }
}
