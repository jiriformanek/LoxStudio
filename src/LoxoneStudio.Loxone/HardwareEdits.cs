using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// Plan device-side edits before the streaming writer reaches the first page.
// Device command attributes never pass through an XML serializer.
internal sealed class HardwareEdits(NativeProject source)
{
    internal Dictionary<string, Action<XElement>> Connectors { get; } = [];
    private readonly HashSet<string> outputs = [];

    public Action<XElement> Prepare(string pageId, PageGraph graph,
        Action<NativeNode, string, XElement>? readSetting = null, HashSet<XElement>? claimed = null,
        Action<string, string>? observeBlock = null)
    {
        var call = graph.Instance;
        var edits = new List<Action<XElement>>();
        var changed = new HashSet<string>();
        var inputs = new HashSet<string>();
        var slots = new HashSet<string>();
        int position = 0;
        foreach (var (name, binding) in call.Inputs) Plan(name, binding, true);
        foreach (var (name, binding) in call.Outputs) Plan(name, binding, false);

        return page =>
        {
            foreach (var edit in edits) edit(page);
            NativeEmitter.Emit(page, source.Index, graph, changed, readSetting, claimed, observeBlock: observeBlock);
        };

        void Plan(string name, Binding binding, bool input)
        {
            if (binding.DeviceId == null) return;
            var hardware = source.Hardware;
            var device = hardware.Channel(binding.DeviceId, input, binding.Type);
            var slot = hardware.Slot(pageId, input, binding);
            string location = $"Page {call.Page}, {name}";
            if (binding.Id != null && slot == null)
                throw new InvalidDataException($"{location}: reference missing or on a different page.");
            if (!(input ? inputs : outputs).Add(device.Id) || slot != null && !slots.Add(slot.Id))
                throw new InvalidDataException($"{location}: duplicate hardware binding.");
            if (slot?.ReferenceId == device.Id) return;
            if (device.LinkType == null || device.First == null || input && binding.Pin != "AQ" ||
                !input && binding.Pin != "AI")
                throw new InvalidDataException($"{location}: unsupported native reference. Configure it in Config.");

            string kind = input ? "InputRef" : "OutputRef";
            string Id(string key) => NativeEmitter.StableId(pageId, $"binding.{kind}.{name}", key, call.Anchor);
            string refId = slot?.Id ?? Id("reference");
            if (slot == null && source.Index.Objects.ContainsKey(refId))
                throw new InvalidDataException($"{location}: generated reference already exists. Rebind the page.");
            if (slot != null) changed.Add(refId);

            if (!input)
            {
                if (hardware.Drivers(device.First).Any() ||
                    source.Index.Objects.Values.Any(o => o.ReferenceId == device.Id && o.Type == "OutputRef"))
                    throw new InvalidDataException($"{location}: the output is already assigned.");
                var signal = slot == null ? Id("AQ") : hardware.Port(slot.Id, "AQ")?.Id
                    ?? throw new InvalidDataException($"{location}: missing output connector.");
                if (slot != null)
                {
                    var links = hardware.Consumers(signal).ToArray();
                    if (links.Length != 1 || links[0].Target.ObjectId != slot.ReferenceId ||
                        links[0].Target.Key != "I" || hardware.Drivers(links[0].Target.Id).Count() != 1)
                        throw new InvalidDataException($"{location}: cannot safely detach the previous output.");
                    Connectors.Add(links[0].Target.Id, pin => SetDriver(pin, null));
                }
                Connectors.Add(device.First, pin => SetDriver(pin, signal));
            }

            int row = position++;
            edits.Add(page =>
            {
                XElement reference;
                if (slot != null)
                {
                    reference = page.Elements("C").Single(n => (string?)n.Attribute("U") == refId);
                    if (reference.Attribute("Text") != null)
                        throw new InvalidDataException($"{location}: text references cannot carry Boolean signals.");
                }
                else
                {
                    int x = input ? 384 : 15168, y = 6144 + row * 384;
                    string[] keys = input ? ["AI", "I", "AQ", "Q"] : ["AI", "AQ"];
                    reference = new XElement("C", new XAttribute("Type", kind), new XAttribute("V", 179),
                        new XAttribute("U", refId), new XAttribute("Px", x), new XAttribute("Py", y),
                        new XAttribute("Px2", x + 2112), new XAttribute("Py2", y + 192),
                        new XAttribute("Cl", "0,0,0"), new XAttribute("Nio", keys.Length), new XAttribute("WF", 18432),
                        keys.Select(k => new XElement("Co", new XAttribute("K", k), new XAttribute("U", Id(k)))));
                    page.Add(reference);
                }
                reference.SetAttributeValue("Title", device.Title);
                reference.SetAttributeValue("Ref", device.Id);
                reference.SetAttributeValue("LinkRefType", device.LinkType);
                reference.SetAttributeValue("Analog", device.Analog ? "true" : null);
                if (!input) return;

                void Link(string key, string? driver)
                {
                    var pin = reference.Elements("Co").SingleOrDefault(c => (string?)c.Attribute("K") == key);
                    if (pin == null && driver == null) return;
                    if (pin == null || pin.Elements("In").Any(i =>
                        source.Index.Connectors[(string)i.Attribute("Input")!].ObjectId != slot?.ReferenceId))
                        throw new InvalidDataException($"{location}: incompatible reference or external driver.");
                    SetDriver(pin, driver);
                }
                Link("AI", device.First);
                Link("I", device.Second);
            });
        }
    }

    private static void SetDriver(XElement pin, string? driver)
    {
        pin.Elements("In").Remove();
        pin.SetAttributeValue("Nc", driver == null ? null : "1");
        if (driver != null) pin.Add(new XElement("In", new XAttribute("Input", driver)));
    }
}
