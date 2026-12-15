using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record LightingBuild(NativeProject Project, ExpandedGraph Graph);

/// <summary>Lower the lighting graph into native pages in a Config 17.3 project.</summary>
public static class LightingCompiler
{
    public static LightingBuild Compile(NativeProject source, LightingPlan plan)
    {
        var index = source.Index;
        if (index.FormatVersion != "285" || index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        if (plan.Rooms.Count == 0 || plan.MotionPulseSeconds <= 0 || plan.TimerPulseSeconds <= 0)
            throw new InvalidDataException("Specify at least one room and positive pulse durations.");

        var graph = RoomLight.Expand(plan.Rooms.Count);
        var edits = new Dictionary<string, Action<XElement>>();
        var pages = index.Pages.ToLookup(p => p.Title);
        var wires = graph.Wires.ToLookup(w => (w.To.StartsWith("root.out.", StringComparison.Ordinal)
            ? w.From : w.To).Split('.')[1]);
        var blocks = graph.Blocks.ToLookup(b => b.Path.Split('.')[1]);
        foreach (var (room, i) in plan.Rooms.Select((room, i) => (room, i)))
        {
            if (room.StartDelaySeconds <= 0 || room.TimeoutSeconds <= 0)
                throw new InvalidDataException($"Page {room.Page} requires positive delays.");
            var matches = pages[room.Page].ToArray();
            if (matches.Length != 1 || edits.ContainsKey(matches[0].Id))
                throw new InvalidDataException($"Page '{room.Page}' must exist once and be mapped only once.");
            string key = $"room[{i}]";
            edits.Add(matches[0].Id, page => Emit(page, index, plan, room, i, blocks[key], wires[key]));
        }
        return new(source.RewritePages(edits), graph);
    }

    private static void Emit(XElement page, ProjectIndex index, LightingPlan plan, LightingRoom room,
        int i, IEnumerable<Block> blocks, IEnumerable<Wire> wires)
    {
        var original = page.Elements("C").ToLookup(c => Required(c, "Type"));
        XElement SelectOne(IEnumerable<XElement> candidates, string role)
        {
            var matches = candidates.ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Page {room.Page} requires one unambiguous {role}.");
            return matches[0];
        }
        string SourceType(XElement node) => index.Objects[Required(node, "Ref")].Type;
        XElement Bind(InputBinding binding)
        {
            if (binding.Pin is not ("Q" or "AQ"))
                throw new InvalidDataException("Expected a digital or analog InputRef output.");
            var node = SelectOne(original["InputRef"].Where(n => SourceType(n) == binding.Source), binding.Source);
            if (!node.Elements("Co").Elements("In").Any())
                throw new InvalidDataException($"Unconnected input reference on page {room.Page}.");
            return Pin(node, binding.Pin);
        }

        var button = Bind(room.Button);
        var motion = Bind(room.Motion);
        if (button.Parent == motion.Parent)
            throw new InvalidDataException("Button and motion must be separate input references.");
        var lamp = SelectOne(original["OutputRef"].Where(n => SourceType(n) == "Actor"), "lamp output");
        var controller = SelectOne(original["LightController2"], "lighting controller");
        var delays = original["OnPulseDelay"].ToArray();
        bool fresh = delays.Length == 0 && !original["And"].Any() && !original["Monoflop"].Any();
        var owners = new Dictionary<string, XElement> { ["controller"] = controller };
        if (!fresh)
        {
            // Both native timers in the fixture have the same title. Identify
            // the resettable timeout by its remanence setting, never by order.
            bool IsTimeout(XElement node) => (string?)Pin(node, "Remanence").Attribute("Inv") == "true";
            owners.Add("timeout", SelectOne(delays.Where(IsTimeout), "remanent timeout"));
            owners.Add("start", SelectOne(delays.Where(d => !IsTimeout(d)), "start delay"));
            owners.Add("pulse", SelectOne(original["Monoflop"], "motion pulse"));
            owners.Add("active", SelectOne(original["And"], "activity gate"));
        }

        var sources = new Dictionary<string, XElement>
        {
            [$"root.in.button[{i}]"] = button, [$"root.in.motion[{i}]"] = motion
        };
        var targets = new Dictionary<string, XElement> { [$"root.out.lamp[{i}]"] = Pin(lamp, "AI") };
        var generated = new Dictionary<string, XElement>();
        string controllerOutput = Required(Pin(controller, "AQ1"), "U");
        foreach (var block in blocks)
        {
            var role = block.Path.Split('.')[2];
            owners.TryGetValue(role, out var previous);
            if (previous != null && Required(previous, "Type") != block.NativeType)
                throw new InvalidDataException($"Unexpected block type for {role}.");
            // Keep the entire room-specific controller profile, scenes, APP
            // identities, remanence and unused parameters. Rebuild its wiring.
            var node = role == "controller" ? new XElement(controller) :
                Helper(block, role, previous, page, controller, room, plan);
            generated.Add(role, node);
            // AND is commutative. Respect an existing reversed input layout to
            // avoid introducing crossed wires or changing connector identities.
            bool reversed = role == "active" && Pin(node, "I1").Elements("In")
                .Any(input => (string?)input.Attribute("Input") == controllerOutput);
            foreach (var pin in node.Elements("Co"))
            {
                var name = Required(pin, "K");
                if (name == (role == "controller" ? "AQ1" : "Q"))
                    sources.Add($"{block.Path}.out.{name}", pin);
                if (reversed) name = name switch { "I1" => "I2", "I2" => "I1", _ => name };
                if (role == "start" && name == "InputTrigger")
                {
                    targets.Add($"{block.Path}.in.{name}[0]", pin);
                    targets.Add($"{block.Path}.in.{name}[1]", pin);
                }
                else targets.Add($"{block.Path}.in.{name}", pin);
            }
        }

        var incoming = new Dictionary<XElement, List<string>>();
        foreach (var wire in wires)
        {
            if (!sources.TryGetValue(wire.From, out var output) || !targets.TryGetValue(wire.To, out var input))
                throw new InvalidDataException($"Unmapped native port for {wire.From} → {wire.To}.");
            if (!incoming.TryGetValue(input, out var ids)) incoming.Add(input, ids = []);
            ids.Add(Required(output, "U"));
        }
        var allowedSources = sources.Values.Select(p => Required(p, "U")).ToHashSet();
        foreach (var pin in generated.Values.Where(n => Required(n, "Type") != "LightController2")
                     .SelectMany(n => n.Elements("Co")))
        {
            if (!incoming.ContainsKey(pin) && pin.Elements("In").Any())
                throw new InvalidDataException($"Page {room.Page} contains an unsupported helper connection.");
        }
        foreach (var (pin, ids) in incoming)
        {
            var old = pin.Elements("In").Select(link => Required(link, "Input")).ToList();
            if (old.Any(id => !allowedSources.Contains(id)))
                throw new InvalidDataException($"Page {room.Page} has an external driver on a managed pin.");
            if (old.Count == ids.Count && old.Order().SequenceEqual(ids.Order()))
                ids.Sort((a, b) => old.IndexOf(a).CompareTo(old.IndexOf(b)));
            pin.Elements("In").Remove();
            pin.Nodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).Remove();
            pin.SetAttributeValue("Nc", ids.Count);
            foreach (var id in ids) pin.Add(new XElement("In", new XAttribute("Input", id)));
        }
        foreach (var (role, node) in generated)
        {
            if (owners.TryGetValue(role, out var prior)) prior.ReplaceWith(node);
            else page.Add(node);
        }
    }

    private static XElement Helper(Block block, string role, XElement? previous, XElement page,
        XElement controller, LightingRoom room, LightingPlan plan)
    {
        // Offsets and sizes use native drawing units. Existing objects retain
        // their original positions and IDs, even when room order changes.
        (string title, int dx, int dy, string[] keys) = role switch
        {
            "pulse" => ("Pulse", -8064, 5184, new[] { "InputTrigger", "Reset", "Remanence", "Time", "Q" }),
            "active" => ("Lit", -5952, 3840, new[] { "I1", "I2", "Q" }),
            "start" => ("Wait", -3840, 2880, new[] { "InputTrigger", "Reset", "Remanence", "Delay", "Time", "Q" }),
            "timeout" => ("Off", -1728, 3840, new[] { "InputTrigger", "Reset", "Remanence", "Delay", "Time", "Q" }),
            _ => throw new InvalidDataException($"Unsupported lighting role {role}.")
        };
        string Id(string key) => StableId(Required(page, "U"), role, key);
        XElement node;
        if (previous is null)
        {
            int x = (int)controller.Attribute("Px")! + dx, y = (int)controller.Attribute("Py")! + dy;
            node = new XElement("C", new XAttribute("Type", block.NativeType),
                new XAttribute("V", Required(controller, "V")), new XAttribute("U", Id("block")),
                new XAttribute("Px", x), new XAttribute("Py", y), new XAttribute("Px2", x + 1344),
                new XAttribute("Py2", y + (role == "timeout" ? 888 : 696)),
                new XAttribute("Cl", "141,255,112"), new XAttribute("Nio", keys.Length), new XAttribute("WF", 16384));
            foreach (var key in keys)
                node.Add(new XElement("Co", new XAttribute("K", key), new XAttribute("U", Id(key))));
            if (role == "timeout") Pin(node, "Remanence").SetAttributeValue("Inv", "true");
        }
        else
        {
            node = new XElement(previous);
            foreach (var key in keys) _ = Pin(node, key);
        }
        node.SetAttributeValue("Title", $"{title} {room.Page}");
        if (role is "start" or "timeout")
            Pin(node, "Delay").SetAttributeValue("Def", XmlConvert.ToString(
                role == "start" ? room.StartDelaySeconds : room.TimeoutSeconds));
        if (role != "active")
            Pin(node, "Time").SetAttributeValue("Def", XmlConvert.ToString(
                role == "pulse" ? plan.MotionPulseSeconds : plan.TimerPulseSeconds));
        return node;
    }

    private static XElement Pin(XElement block, string key)
    {
        var matches = block.Elements("Co").Where(c => (string?)c.Attribute("K") == key).ToArray();
        return matches.Length == 1 ? matches[0] :
            throw new InvalidDataException($"Expected one {key} connector on {Required(block, "Type")}.");
    }

    private static string Required(XElement node, string key) => (string?)node.Attribute(key)
        ?? throw new InvalidDataException($"Missing {key} on {node.Name}.");

    private static string StableId(string page, string role, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"LoxoneStudio/RoomLight/{page}/{role}/{key}"));
        string hex = Convert.ToHexStringLower(hash);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-ffff{hex[16..28]}";
    }
}
