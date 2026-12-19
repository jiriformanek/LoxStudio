using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LoxStudio.Loxone;

internal static class NativeEmitter
{
    internal static void Emit(XElement page, ProjectIndex index, PageGraph graph, HashSet<string> changed,
        Action<NativeNode, string, XElement>? readSetting = null, HashSet<XElement>? claimed = null,
        Action<string, string>? observeSource = null, Action<string, string>? observeBlock = null)
    {
        var call = graph.Instance;
        var objects = page.Elements("C").ToLookup(o => Attribute(o, "Type"));
        claimed ??= [];
        var sources = new Dictionary<string, XElement>();
        foreach (var (name, pin) in graph.PublishedDrivers)
            sources.Add("root.in." + name, new XElement("Co", new XAttribute("U", pin)));
        foreach (var (path, external) in graph.External)
        {
            var pages = index.Pages.Where(p => p.Title == external.Writer.Page).ToArray();
            if (pages.Length != 1) throw new InvalidDataException("Global writer needs a unique native page.");
            var id = StableId(pages[0].Id, external.Path, external.Pin, external.Writer.Anchor);
            sources.Add(path, new XElement("Co", new XAttribute("U", id)));
        }
        var connected = graph.Wires.Select(w => w.To).ToHashSet();
        var read = graph.Wires.Select(w => w.From).ToHashSet();
        var targets = new Dictionary<string, XElement>();
        var gates = new List<XElement>();
        var sharedCommands = new HashSet<XElement>();
        var managed = new List<XElement>();

        XElement Select(IEnumerable<XElement> candidates, string role)
        {
            var matches = candidates.Take(2).ToArray();
            if (matches.Length != 1 || !claimed.Add(matches[0]))
                throw new InvalidDataException($"Page {call.Page} requires one unambiguous, distinct {role}.");
            return matches[0];
        }

        XElement Bind(string name, Binding binding, bool input)
        {
            var reference = Select(objects[input ? "InputRef" : "OutputRef"].Where(o =>
                (binding.Id == null || Attribute(o, "U") == binding.Id) &&
                (binding.DeviceId == null || Attribute(o, "Ref") == binding.DeviceId) &&
                index.Objects[Attribute(o, "Ref")].Type == binding.Type), $"{name} ({binding.Type})");
            if (input && !reference.Elements("Co").Elements("In").Any())
                throw new InvalidDataException($"Unconnected input reference {name} on page {call.Page}.");
            return Pin(reference, binding.Pin);
        }

        foreach (var (name, binding) in call.Inputs) sources.Add($"root.in.{name}", Bind(name, binding, true));
        foreach (var (name, binding) in call.Outputs) targets.Add($"root.out.{name}", Bind(name, binding, false));

        // Adoption is explicit. With no existing helper set, generate the set from scratch.
        var adoptExisting = graph.Blocks.Any(b => b.Adopt != null && !Primitive.Get(b.NativeType).Imported &&
            objects[b.NativeType].Any());
        var byId = page.Elements("C").ToDictionary(o => Attribute(o, "U"));
        int position = 0;
        foreach (var block in graph.Blocks)
        {
            var spec = Primitive.Get(block.NativeType);
            var title = $"{block.Label ?? block.Path[5..]} {call.Page}";
            string Id(string key) => StableId(Attribute(page, "U"), block.Path, key, call.Anchor);
            XElement? prior = null;
            if (block.Adopt is not ({ Id: not null } or { Title: not null }) &&
                byId.TryGetValue(Id("block"), out var stable))
            {
                if (Attribute(stable, "Type") != block.NativeType || !claimed.Add(stable))
                    throw new InvalidDataException($"Conflicting generated identity for {block.Path}.");
                prior = stable;
            }
            else if (spec.Imported && !block.CreateConfigurable || block.Adopt != null && (adoptExisting || block.Adopt.Id != null || block.Adopt.Title != null))
            {
                var selector = block.Adopt;
                var candidates = objects[block.NativeType].Where(o =>
                    (selector?.Id == null || Attribute(o, "U") == selector.Id) &&
                    (selector?.Title == null || (string?)o.Attribute("Title") == selector.Title));
                if (selector?.Remanent is bool remanent)
                {
                    // After migration a parameter can change remanence. Prefer the
                    // already assigned label to keep the timer's identity on rebuild.
                    var labeled = candidates.Where(o => (string?)o.Attribute("Title") == title).ToArray();
                    candidates = labeled.Length != 0 ? labeled : candidates.Where(o =>
                        ((string?)Pin(o, "Remanence").Attribute("Inv") == "true") == remanent);
                }
                prior = Select(candidates, block.Path);
            }
            else if (block.Adopt is { Id: not null } or { Title: not null })
                throw new InvalidDataException($"Missing selected block {block.Path} on {call.Page}.");

            var node = prior ?? (block.CreateConfigurable ? CreateConfigurable(spec, Id, position, page) : Create(spec, Id, position));
            if (block.DigitalTimer && (string?)node.Attribute("Analog") == "true")
                throw new InvalidDataException("A digital weekly timer needs a digital Config schedule.");
            observeBlock?.Invoke(block.Path, Attribute(node, "U"));
            if (block.NativeType == "Memory" && (string?)node.Attribute("Tp") != "0")
                throw new InvalidDataException("Only a digital Memory block can store a Boolean signal.");
            position++;
            foreach (var key in spec.Keys) _ = Pin(node, key);
            if ((prior == null || call.KeepTitles != true) &&
                (block.Label != null || !spec.Imported && block.Adopt?.Wired != true)) node.SetAttributeValue("Title", title);
            foreach (var (key, value) in block.Settings)
            {
                var pin = Pin(node, key);
                if (NativeProperties.Setting(block.NativeType, key) != null && pin.Elements("In").Any())
                    throw new InvalidDataException($"{key} on {call.Page} is wired in Config.");
                if (prior != null) readSetting?.Invoke(block, key, pin);
                if (key == "Remanence") pin.SetAttributeValue("Inv", value.GetBoolean() ? "true" : null);
                else pin.SetAttributeValue("Def", XmlConvert.ToString(value.GetDecimal()));
            }
            if (prior == null) page.Add(node);
            if (block.NativeType is "And" or "Or") gates.Add(node);
            if (!spec.Imported) managed.Add(node);
            foreach (var port in spec.Block.Outputs)
            {
                string name = $"{block.Path}.out.{port.Name}";
                if (spec.Keys.Contains(port.Name) || read.Contains(name)) sources.Add(name, Pin(node, port.Name));
            }
            foreach (var port in spec.Block.Inputs)
            {
                string name = $"{block.Path}.in.{port.Name}";
                if ((spec.PreserveUnused || !spec.Keys.Contains(port.Name)) && !connected.Contains(name)) continue;
                var pin = Pin(node, port.Name);
                if (block.NativeType is "AutoJalousie" or "CentralShade" && port.Name == "Shade")
                    sharedCommands.Add(pin);
                if (port.Type is Core.FixedArray array)
                    for (int i = 0; i < array.Length; i++) targets.Add($"{name}[{i}]", pin);
                else targets.Add(name, pin);
            }
        }

        if (observeSource != null)
            foreach (var (path, pin) in sources)
                observeSource(path, Attribute(pin, "U"));

        var incoming = targets.Values.Distinct().ToDictionary(p => p, _ => new List<string>());
        foreach (var wire in graph.Wires)
        {
            var ids = incoming[targets[wire.To]];
            string id = Attribute(sources[wire.From], "U");
            if (ids.Contains(id)) throw new InvalidDataException($"Duplicate native link at {wire.To}.");
            ids.Add(id);
        }

        foreach (var node in managed)
            foreach (var pin in node.Elements("Co"))
                if (!incoming.ContainsKey(pin) && pin.Elements("In").Any())
                    throw new InvalidDataException($"Page {call.Page} contains an unsupported helper connection.");

        // Keep a reversed commutative gate when it already has the desired drivers.
        foreach (var gate in gates)
        {
            var a = Pin(gate, "I1");
            var b = Pin(gate, "I2");
            if (a.Attribute("Inv") == null && b.Attribute("Inv") == null &&
                Drivers(a).SequenceEqual(incoming[b]) && Drivers(b).SequenceEqual(incoming[a]))
                (incoming[a], incoming[b]) = (incoming[b], incoming[a]);
        }
        var allowed = sources.Values.Select(p => Attribute(p, "U")).ToHashSet();
        if (changed.Count > 0)
        {
            var managedPins = incoming.Keys.Select(p => Attribute(p, "U")).ToHashSet();
            foreach (var link in index.Connections.Where(c => changed.Contains(c.Source.ObjectId) &&
                         index.Objects[c.Source.ObjectId].Type == "InputRef"))
            {
                if (!managedPins.Contains(link.Target.Id))
                    throw new InvalidDataException($"Page {call.Page} has a shared input reference. Rebinding would change unrelated wiring.");
                allowed.Add(link.Source.Id);
            }
        }
        foreach (var (pin, ids) in incoming)
        {
            var old = Drivers(pin).ToList();
            if (sharedCommands.Contains(pin))
            {
                // Add only the requested command. Retain every independent
                // driver, including wake pulses and cross-page commands.
                ids.AddRange(old.Where(id => !allowed.Contains(id)).Except(ids).ToArray());
            }
            if (old.Any(id => !allowed.Contains(id)) && !sharedCommands.Contains(pin))
                throw new InvalidDataException($"Page {call.Page} has an external driver on managed pin {Attribute(pin, "K")}.");
            if (old.Count == ids.Count && old.ToHashSet().SetEquals(ids)) continue;
            pin.Nodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).Remove();
            // Retain order and vendor metadata for connections that survive a build.
            foreach (var link in pin.Elements("In").ToArray())
            {
                string driver = Attribute(link, "Input");
                if (!ids.Remove(driver)) link.Remove();
            }
            int count = pin.Elements("In").Count() + ids.Count;
            pin.SetAttributeValue("Nc", count == 0 ? null : count);
            foreach (var id in ids) pin.Add(new XElement("In", new XAttribute("Input", id)));
        }
    }

    // Format 285, controller revision 179. Keep native connector order, including
    // OutputAPI, which isn't a scalar Blueprint pin. No borrowed visualization,
    // room, permissions or command wiring from another group.
    internal static XElement CreateShadingGroup(Func<string, string> id, int position)
    {
        string[] keys = ["InputTrigger", "InputTriggerUp", "InputTriggerDown", "EndUp", "EndDown", "Shade",
            "AutoShade", "EnAutoShade", "ReactAutoShade", "Safety", "Stop", "ManualPosition",
            "ManualLamelle", "Gesture", "InputDisable", "OutOpen", "OutClose", "OutputAPI"];
        var item = Create(Primitive.Get("CentralShade") with { Keys = keys }, id, position);
        item.SetAttributeValue("Px2", (int)item.Attribute("Px")! + 2688);
        item.SetAttributeValue("Py2", (int)item.Attribute("Py")! + 2808);
        item.SetAttributeValue("SpStates", id("state1") + "," + id("state2"));
        item.Add(new XElement("IoData"), new XElement("Display", new XAttribute("Unit", "<v.1>")),
            new XElement("COHist", new XAttribute("TRK_NE", 0), new XAttribute("TRK_MAX", 100)));
        return item;
    }

    // Generate the complete format-285 Pin and calendar structure of a
    // configurable digital schedule or app switch, with no inherited commands.
    internal static XElement CreateConfigurable(Primitive spec, Func<string, string> id, int position, XElement page)
    {
        bool timer = spec.Block.Name == "DayTimer";
        bool pulse = spec.Block.Name == "PButtonT";
        if (!timer && !pulse && spec.Block.Name != "PushButton")
            throw new InvalidDataException($"Cannot create configurable {spec.Block.Name}.");
        string[] keys = timer
            ? ["InputTrigger", "Reset", "RtD", "PulseTime", "Remanence", "Manual", "Mode", "AQ", "Qon", "Qoff", "AQm", "AQmt", "OutputAPI"]
            : pulse ? ["InputTrigger", "Reset", "InputDisable", "Remanence", "Time", "Q", "OutputAPI"]
            : ["InputTrigger", "On", "Reset", "InputDisable", "Remanence", "Q", "Qon", "Qoff", "OutputAPI"];
        var item = Create(spec with { Keys = keys }, id, position);
        item.SetAttributeValue("WF", 16384);
        item.SetAttributeValue("Px2", (int)item.Attribute("Px")! + 2688);
        item.SetAttributeValue("Py2", (int)item.Attribute("Py")! + (timer || pulse ? 888 : 1272));
        if (!pulse)
            item.SetAttributeValue("SpStates", string.Join(",", Enumerable.Range(0, timer ? 2 : 3).Select(n => id("state" + n))));
        if (timer)
        {
            item.SetAttributeValue("UserModes", 0);
            item.SetAttributeValue("Modes", string.Join(",", Enumerable.Range(4, 7).Select(day =>
                $"00000000-0000-{day:x4}-1500000000000000")));
            item.SetAttributeValue("On", "");
            item.SetAttributeValue("Off", "");
        }
        Pin(item, "Remanence").SetAttributeValue("Inv", "true");
        var presentation = page.Elements("C").FirstOrDefault(n => (string?)n.Attribute("Type") == "HeatIRoomController2")?.Element("IoData")
            ?? page.Element("IoData");
        var io = new XElement("IoData", new XAttribute("Visu", "true"));
        foreach (string key in new[] { "Pr", "Cr", "Ugr", "Ugx" })
            if (presentation?.Attribute(key) is { } value) io.Add(new XAttribute(value));
        item.Add(io);
        if (pulse) item.Add(new XElement("COHist", new XAttribute("TRK_NE", 0), new XAttribute("TRK_MAX", 100)));
        else item.Add(new XElement("Display", new XAttribute("Unit", "<v.1>")));
        return item;
    }

    internal static XElement Create(Primitive spec, Func<string, string> id, int position)
    {
        int x = 2880 + (position % 5) * 2112, y = 8640 + (position / 5) * 1344;
        int height = spec.Block.Name switch
        {
            "Not" => 504, "OnPulseDelay" or "RSFlipFlop" or "MultiClick" or "AnalogThresholdTrigger" or "AMemory" => 888,
            "LongClick" => 1272, _ => 696
        };
        var node = new XElement("C", new XAttribute("Type", spec.Block.Name),
            new XAttribute("V", 179), new XAttribute("U", id("block")),
            new XAttribute("Px", x), new XAttribute("Py", y), new XAttribute("Px2", x + 1344),
            new XAttribute("Py2", y + height), new XAttribute("Cl", "141,255,112"),
            new XAttribute("Nio", spec.Keys.Length), new XAttribute("WF", 16384));
        if (spec.Block.Name == "Greater") node.SetAttributeValue("WF", 131072);
        if (spec.Block.Name == "GreaterEqual") node.SetAttributeValue("WF", 147456);
        if (spec.Block.Name == "MultiClick") node.Attribute("WF")!.Remove();
        foreach (var key in spec.Keys)
        {
            var pin = new XElement("Co", new XAttribute("K", key), new XAttribute("U", id(key)));
            if (key is "V1" or "V2" or "V3" or "V4") pin.SetAttributeValue("Def", key[1..]);
            node.Add(pin);
        }
        return node;
    }

    private static IEnumerable<string> Drivers(XElement pin) => pin.Elements("In").Select(e => Attribute(e, "Input"));

    private static XElement Pin(XElement block, string key)
    {
        var matches = block.Elements("Co").Where(c => (string?)c.Attribute("K") == key).ToArray();
        return matches.Length == 1 ? matches[0] :
            throw new InvalidDataException($"Expected one {key} connector on {Attribute(block, "Type")}.");
    }

    private static string Attribute(XElement node, string key) => (string?)node.Attribute(key)
        ?? throw new InvalidDataException($"Missing {key} on {node.Name}.");

    internal static string StableId(string page, string path, string key, InstanceAnchor? anchor = null)
    {
        if (anchor != null) path = $"anchor/{anchor.Id}/{path}";
        // This namespace is part of the persisted ID algorithm. Keep it stable
        // across application renames so existing workspace bindings still resolve.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"LoxoneStudio/{page}/{path}/{key}"));
        string hex = Convert.ToHexStringLower(hash);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-ffff{hex[16..28]}";
    }
}
