using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

public sealed record NativeChange(string Page, string Block, string Change, string Before, string After);

public sealed partial class NativeProject
{
    // Review the actual re-indexed file, including device-side edits outside the page.
    public IReadOnlyList<NativeChange> CompareTo(NativeProject result)
    {
        static Dictionary<string, XElement> Nodes(XElement element) =>
            element.Descendants("C").ToDictionary(e => (string)e.Attribute("U")!);
        var left = Nodes(root);
        var right = Nodes(result.root);
        var changes = new List<NativeChange>();
        static string Describe(NativeObject item) =>
            $"{item.Type} {item.Title} [{item.Id[..Math.Min(8, item.Id.Length)]}]";
        string ObjectName(string id) => Describe(result.Index.Objects.GetValueOrDefault(id) ?? Index.Objects[id]);
        string PinName(string id)
        {
            var pin = result.Index.Connectors.GetValueOrDefault(id) ?? Index.Connectors[id];
            return ObjectName(pin.ObjectId) + "." + pin.Key;
        }
        foreach (var id in left.Keys.Union(right.Keys))
        {
            var obj = result.Index.Objects.GetValueOrDefault(id) ?? Index.Objects[id];
            var page = obj.Type is "User" or "UserGroup" ? "Users & groups" : obj.PageId == null ? "Hardware" : (result.Index.Objects.GetValueOrDefault(obj.PageId)
                ?? Index.Objects[obj.PageId]).Title;
            void Add(string kind, string? before, string? after)
            {
                if (before != after) changes.Add(new(page, Describe(obj), kind, before ?? "—", after ?? "—"));
            }

            var a = left.GetValueOrDefault(id);
            var b = right.GetValueOrDefault(id);
            if (a == null || b == null) Add(a == null ? "Add block" : "Remove block",
                a == null ? null : Describe(obj), b == null ? null : Describe(obj));
            else
            {
                if (obj.Type == "OutputRef" && Index.Objects[id].PageId is { } previous && obj.PageId != previous)
                    Add("Output page", Index.Objects[previous].Title, page);
                WeeklySchedule.Compare(a, b, Add);
                if (obj.Type == "PulseAt") Add("Pulse time (s)", (string?)a.Attribute("Sec"), (string?)b.Attribute("Sec"));
                if (obj.Type == "Radio")
                    for (int n = 1; n <= 9; n++) Add("Label " + n, (string?)a.Attribute("T" + n), (string?)b.Attribute("T" + n));
                if (a.Element("IoData") != null || b.Element("IoData") != null)
                    foreach (var (key, caption) in AppPresentation.Fields)
                    {
                        string? Display(XElement item)
                        {
                            var value = AppPresentation.Read(item, key);
                            if (key is "Visu" or "UseInFav" or "StateOnly") return value == "true" ? "Yes" : "No";
                            if (key is "Pr" or "Cr" && value != null && Index.Objects.TryGetValue(value, out var target))
                                return target.Title + " · " + value[..Math.Min(value.Length, 8)];
                            return value;
                        }
                        Add("App · " + caption, Display(a), Display(b));
                    }
                foreach (string key in new[] { "Title", "Type", "Analog", "LinkRefType" })
                    Add(key, (string?)a.Attribute(key), (string?)b.Attribute(key));
            }
            string? Reference(XElement? node) => (string?)node?.Attribute("Ref") is string target
                ? ObjectName(target) : null;
            if (obj.Type == "CentralShade")
            {
                string Members(XElement? node) => string.Join(", ",
                    ((string?)node?.Attribute("rec") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(id => right.ContainsKey(id) || left.ContainsKey(id) ? ObjectName(id) : id));
                Add("Assigned blinds", Members(a), Members(b));
            }
            if (obj.Type is "InputRef" or "OutputRef") Add("Hardware binding", Reference(a), Reference(b));

            static Dictionary<string, XElement> Pins(XElement? node) =>
                node?.Elements("Co").ToDictionary(p => (string)p.Attribute("U")!) ?? [];
            var oldPins = Pins(a);
            var newPins = Pins(b);
            foreach (var key in oldPins.Keys.Union(newPins.Keys))
            {
                var old = oldPins.GetValueOrDefault(key);
                var next = newPins.GetValueOrDefault(key);
                string port = (string)(next ?? old)!.Attribute("K")!;
                if (obj.PageId != null)
                {
                    Add(port + " default", (string?)old?.Attribute("Def"), (string?)next?.Attribute("Def"));
                    Add(port == "Remanence" ? port : port + " inverted",
                        (string?)old?.Attribute("Inv"), (string?)next?.Attribute("Inv"));
                }
                static IEnumerable<string> Drivers(XElement? pin) =>
                    pin?.Elements("In").Select(e => (string)e.Attribute("Input")!) ?? [];
                foreach (var from in Drivers(old).Except(Drivers(next))) Add("Disconnect " + port, PinName(from), null);
                foreach (var from in Drivers(next).Except(Drivers(old))) Add("Connect " + port, null, PinName(from));
            }
        }
        var oldSecurity = ReadSecurity().ToDictionary(p => p.Id);
        var newSecurity = result.ReadSecurity().ToDictionary(p => p.Id);
        string SecurityName(string id) => result.Index.Objects.GetValueOrDefault(id)?.Title ??
            Index.Objects.GetValueOrDefault(id)?.Title ?? id;
        foreach (var id in oldSecurity.Keys.Intersect(newSecurity.Keys))
        {
            var a = oldSecurity[id];
            var b = newSecurity[id];
            string block = (a.Group ? "Group " : "User ") + a.Name;
            void SecurityChange(string kind, string before, string after)
            {
                if (before != after) changes.Add(new("Users & groups", block, kind, before, after));
            }
            SecurityChange("Members", string.Join(", ", a.Members.Select(SecurityName).Order()),
                string.Join(", ", b.Members.Select(SecurityName).Order()));
            static string Access(int value) => value switch
            {
                0 => "Unset", 1 => "Internal", 2 => "External", 3 => "Both", 16 => "Restricted", _ => value.ToString()
            };
            foreach (var target in a.Permissions.Keys.Union(b.Permissions.Keys))
                SecurityChange("Access · " + SecurityName(target), Access(a.Permissions.GetValueOrDefault(target)),
                    Access(b.Permissions.GetValueOrDefault(target)));
        }
        return changes.OrderBy(c => c.Page).ThenBy(c => c.Block).ToArray();
    }
}
