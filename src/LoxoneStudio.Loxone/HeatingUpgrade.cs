using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// An explicit per-page migration to the native heating-only controller pair.
// The templates are existing Config blocks from the same project and format.
public sealed record HeatingUpgrade(string Controller, string ThermostatTemplate, string SourceTemplate)
{
    internal string SourceId(string page) => NativeEmitter.StableId(page, "heating/" + Controller, "source");

    internal static NativeProject Materialize(NativeProject original, SubgraphProgram program)
    {
        var changes = new Dictionary<string, Action<XElement>>();
        foreach (var (page, design) in program.Pages ?? [])
        {
            if (design.HeatingUpgrades is not { Length: > 0 } upgrades) continue;
            if (upgrades.Select(u => u.Controller).Distinct().Count() != upgrades.Length)
                throw new InvalidDataException("A floor heating controller is upgraded more than once.");
            changes.Add(page, element =>
            {
                foreach (var upgrade in upgrades)
                    upgrade.Apply(original, page, element);
            });
        }
        return changes.Count == 0 ? original : original.RewritePages(changes);
    }

    private void Apply(NativeProject original, string page, XElement element)
    {
        static string Id(XElement node) => (string)node.Attribute("U")!;
        static XElement Pin(XElement block, string key) => block.Elements("Co").Single(p => (string?)p.Attribute("K") == key);
        XElement Template(string id, string type)
        {
            if (!original.Index.Objects.TryGetValue(id, out var item) || item.Type != type || item.PageId == null)
                throw new InvalidDataException($"Choose an existing {type} template for the heating upgrade.");
            return original.CopyPage(item.PageId).Elements("C").Single(b => Id(b) == id);
        }
        var old = element.Elements("C").SingleOrDefault(b => Id(b) == Controller && (string?)b.Attribute("Type") == "IRoomcontrol")
            ?? throw new InvalidDataException("The first-generation thermostat for the heating upgrade is missing.");
        var room = Template(ThermostatTemplate, "HeatIRoomController2");
        var source = Template(SourceTemplate, "HVACController");
        if ((string?)room.Attribute("Objects") != SourceTemplate || (string?)room.Attribute("SourceCap") != "1")
            throw new InvalidDataException("Choose a template with one assigned heating-only source.");
        var oldPins = old.Elements("Co").ToDictionary(p => (string)p.Attribute("K")!);
        var supported = new HashSet<string> { "Temp", "Window", "Move", "Comfort", "Save", "Reset", "DisMv", "Stop", "Q" };
        foreach (var (key, pin) in oldPins)
            if (!supported.Contains(key) && (pin.Elements("In").Any() ||
                original.Index.Connections.Any(c => c.Source.Id == Id(pin))))
                throw new InvalidDataException($"The thermostat has an additional connection on {key}. Review it before upgrading.");

        string Stable(string part) => NativeEmitter.StableId(page, "heating/" + Controller, part);
        void CopyBlock(XElement block, string id, string part)
        {
            block.SetAttributeValue("U", id);
            foreach (var pin in block.Elements("Co"))
            {
                string key = (string)pin.Attribute("K")!;
                pin.SetAttributeValue("U", Stable(part + "/" + key));
                pin.Elements("In").Remove();
                pin.SetAttributeValue("Nc", null);
            }
            if (block.Attribute("SpStates") is { } states)
                states.Value = string.Join(",", states.Value.Split(',').Select((_, n) => Stable(part + "/state/" + n)));
        }
        CopyBlock(room, Controller, "thermostat");
        CopyBlock(source, SourceId(page), "source");
        room.SetAttributeValue("UUIDTimer", Stable("schedule"));
        room.SetAttributeValue("Objects", SourceId(page));
        room.SetAttributeValue("Title", (string?)old.Attribute("Desc") ?? (string?)old.Attribute("Title"));
        room.SetAttributeValue("Desc", (string?)old.Attribute("Desc"));
        room.SetAttributeValue("StatsType", (string?)old.Attribute("StatsType"));
        foreach (string key in new[] { "Px", "Py", "Px2", "Py2" })
            room.SetAttributeValue(key, (string?)old.Attribute(key));
        if (old.Element("IoData") is { } io)
        {
            room.Element("IoData")?.Remove();
            room.Add(new XElement(io));
            source.Element("IoData")?.Remove();
            var sourcePresentation = new XElement(io);
            sourcePresentation.SetAttributeValue("Visu", null);
            source.Add(sourcePresentation);
        }

        static void Transfer(XElement from, XElement to)
        {
            foreach (string attr in new[] { "U", "Def", "Inv", "Nc" })
                to.SetAttributeValue(attr, (string?)from.Attribute(attr));
            to.Add(from.Elements("In").Select(e => new XElement(e)));
        }
        foreach (string key in new[] { "Temp", "Window", "Move", "Comfort", "Save", "Reset", "DisMv",
                     "TComfort", "TDeepSleep", "TMax", "TimeMove", "TimeC", "TimeS", "TimeMv", "THCelvin", "TCCelvin" })
            Transfer(oldPins[key], Pin(room, key));
        // Keep the digital output and lock pin UUIDs so existing relay, meter,
        // and auxiliary consumers continue to reference the same connectors.
        Transfer(oldPins["Stop"], Pin(source, "Stop"));
        Transfer(oldPins["Q"], Pin(source, "OutHeat1"));
        var eco = (string?)oldPins["TSave"].Attribute("Def");
        foreach (string key in new[] { "TSave", "TSaveL", "TSaveU" })
            Pin(room, key).SetAttributeValue("Def", eco);
        Pin(room, "TExcess").SetAttributeValue("Def", (string?)oldPins["TMore"].Attribute("Def"));
        Pin(room, "AMode").SetAttributeValue("Def", "1");
        // Native format 285: Mode 1 is heating only. The floor is regulated
        // by the assigned room controller and its explicit safety lock.
        Pin(source, "Mode").SetAttributeValue("Def", "1");
        Pin(source, "Average").SetAttributeValue("Def", "0");

        // The v2 controller has one calendar for its active heating/cooling
        // mode. Retain the heating calendar's weekdays and operating modes;
        // the v1 empty-house and heat-protection entries map to v2 protection.
        var heating = new XElement(old.Element("TimerHeat") ?? throw new InvalidDataException("Missing first-generation heating schedule."));
        heating.Name = "Timer";
        heating.SetAttributeValue("M", "5");
        foreach (var entry in heating.Elements("Entry"))
        {
            int value = (int?)entry.Attribute("V") ?? 0;
            entry.SetAttributeValue("V", value switch
            {
                0 => null, 1 => "1", 3 or 4 => "2",
                _ => throw new InvalidDataException("The legacy heating calendar contains an unsupported temperature mode.")
            });
        }
        room.Element("Timer")!.ReplaceWith(heating);
        _ = WeeklySchedule.Read(room);
        old.ReplaceWith(room, source);
        NativePageLayout.Place(element, [source]);
    }
}
