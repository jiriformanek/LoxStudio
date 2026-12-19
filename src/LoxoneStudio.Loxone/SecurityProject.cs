using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// Only identity, membership and permission data enter a workspace. Native
// passwords, tokens, access codes and authentication attributes stay in Config.
public sealed record SecurityPrincipal(string Id, string Name, bool Group,
    string[] Members, Dictionary<string, int> Permissions)
{
    public bool FullAccess { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Kind => Group ? "Groups" : "Users";
}
public sealed record SecurityPlan(SecurityPrincipal[] Baseline, SecurityPrincipal[] Desired);
public sealed record SecurityTarget(string Id, string Name, string Kind, int? PermissionType)
{
    public string? RoomTarget { get; init; }
    public string? CategoryTarget { get; init; }
}

public sealed partial class NativeProject
{
    private static readonly Dictionary<int, int> PermissionBits = new()
    {
        [1] = 4, [2] = 8, [3] = 1, [4] = 32, [5] = 64, [6] = 128,
        [7] = 256, [8] = 512, [9] = 1024, [10] = 2048, [11] = 4096, [12] = 8192
    };

    public SecurityPrincipal[] ReadSecurity() => root.Descendants("C")
        .Where(n => (string?)n.Attribute("Type") is "User" or "UserGroup")
        .Select(n => new SecurityPrincipal((string)n.Attribute("U")!, (string?)n.Attribute("Title") ?? "",
            (string?)n.Attribute("Type") == "UserGroup",
            ((string?)n.Attribute("User") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Concat(((string?)n.Attribute("UserGroups") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                .Order(StringComparer.Ordinal).ToArray(),
            (n.Element("PH")?.Elements("PRM") ?? []).Where(p => p.Attribute("REF") != null)
                .GroupBy(p => (string)p.Attribute("REF")!)
                .ToDictionary(g => g.Key, g => g.Any(p => (int?)p.Attribute("ACT") == 16)
                    ? 16 : g.Aggregate(0, (v, p) => v | ((int?)p.Attribute("ACT") ?? 0))))
            { FullAccess = (string?)n.Attribute("Type") == "UserGroup" && (string?)n.Attribute("Rights") == "-1" })
        .OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();

    public SecurityTarget[] SecurityTargets()
    {
        var referenced = root.Descendants("PRM").Select(n => (string?)n.Attribute("REF")).OfType<string>().ToHashSet();
        var nodes = root.Descendants("C").ToArray();
        var scopes = nodes.Where(n => (string?)n.Attribute("Type") == "RightGroup")
            .GroupBy(n => ((string?)n.Attribute("GT"), (string?)n.Attribute("Title")))
            .ToDictionary(g => g.Key, g => (string)g.First().Attribute("U")!);
        return nodes
        .Where(n => (string?)n.Attribute("Type") is "Permission" or "RightGroup" ||
            AppPresentation.Read(n, "Visu") == "true" || referenced.Contains((string)n.Attribute("U")!))
        .Where(n => (string?)n.Attribute("Type") is not ("User" or "UserGroup"))
        .Select(n => new SecurityTarget((string)n.Attribute("U")!, (string?)n.Attribute("Title") ?? "",
            (string?)n.Attribute("Type") switch
            {
                "Permission" => "Rights",
                "RightGroup" => (string?)n.Attribute("GT") == "1" ? "Rooms" : "Categories",
                _ => "Functions"
            }, (string?)n.Attribute("Type") == "Permission" ? (int?)n.Attribute("PT") : null)
            {
                RoomTarget = Scope("1", AppPresentation.Read(n, "Pr")),
                CategoryTarget = Scope("2", AppPresentation.Read(n, "Cr"))
            }).ToArray();

        string? Scope(string kind, string? id)
        {
            if (string.IsNullOrEmpty(id) || !Index.Objects.TryGetValue(id, out var item)) return null;
            return scopes.GetValueOrDefault((kind, item.Title));
        }
    }

    internal static bool SamePrincipal(SecurityPrincipal? a, SecurityPrincipal? b) =>
        a == null || b == null ? a == b :
        a.Id == b.Id && a.Name == b.Name && a.Group == b.Group && a.FullAccess == b.FullAccess &&
        a.Members.Order(StringComparer.Ordinal).SequenceEqual(b.Members.Order(StringComparer.Ordinal)) &&
        a.Permissions.Count == b.Permissions.Count &&
        a.Permissions.All(p => b.Permissions.GetValueOrDefault(p.Key, -1) == p.Value);

    // Merge at principal granularity. A changed principal on both sides must
    // be explicitly resolved in the management dialog before compilation.
    public static SecurityPrincipal[] MergeSecurity(SecurityPlan plan, SecurityPrincipal[] config,
        Func<string, bool>? useStudio = null)
    {
        var baseline = plan.Baseline.ToDictionary(p => p.Id);
        var desired = plan.Desired.ToDictionary(p => p.Id);
        var result = config.ToDictionary(p => p.Id);
        foreach (var id in baseline.Keys.Union(desired.Keys))
        {
            var before = baseline.GetValueOrDefault(id);
            var after = desired.GetValueOrDefault(id);
            if (SamePrincipal(before, after)) continue;
            var current = result.GetValueOrDefault(id);
            if (!SamePrincipal(before, current) && !SamePrincipal(after, current))
            {
                if (useStudio == null) throw new InvalidDataException("User permissions changed in Config. Open Users & groups to review the conflict.");
                if (!useStudio(after?.Name ?? before?.Name ?? id)) continue;
            }
            if (after == null) result.Remove(id); else result[id] = after;
        }
        return result.Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
    }

    public NativeProject ApplySecurity(SecurityPlan? plan)
    {
        if (plan == null) return this;
        var current = ReadSecurity();
        var merged = MergeSecurity(plan, current);
        var old = current.ToDictionary(p => p.Id);
        var directory = merged.ToDictionary(p => p.Id);
        var targets = SecurityTargets().ToDictionary(t => t.Id);
        var edits = new Dictionary<string, Action<XElement>>();
        var newGroups = new List<XElement>();
        foreach (var p in merged)
        {
            if (!old.TryGetValue(p.Id, out var previous))
            {
                if (!p.Group || p.FullAccess || Index.Objects.ContainsKey(p.Id) || string.IsNullOrWhiteSpace(p.Name) ||
                    p.Name.Any(char.IsControl) || p.Name.Contains(','))
                    throw new InvalidDataException("New accounts must be created in Config. New groups require a valid name.");
                previous = new(p.Id, p.Name, true, [], new());
            }
            if (old.ContainsKey(p.Id) && SamePrincipal(previous, p)) continue;
            if (p.Group != previous.Group || p.Name != previous.Name || p.FullAccess != previous.FullAccess)
                throw new InvalidDataException("Rename users and groups in Config.");
            if (p.FullAccess && (p.Permissions.Count != previous.Permissions.Count ||
                p.Permissions.Any(k => previous.Permissions.GetValueOrDefault(k.Key, -1) != k.Value)))
                throw new InvalidDataException("The full-access group's permissions are managed in Config.");
            if (!p.Group && p.Members.Length != 0)
                throw new InvalidDataException("Only groups can contain members.");
            if (p.Members.Any(id => !directory.ContainsKey(id)))
                throw new InvalidDataException("A group member is missing from Config.");
            foreach (var (id, value) in p.Permissions)
                if (!previous.Permissions.TryGetValue(id, out int original) || original != value)
                    if (!targets.ContainsKey(id) || value is not (1 or 2 or 3 or 16))
                        throw new InvalidDataException("Unsupported permission target or value.");
            void Write(XElement node)
            {
                if (p.Group && !previous.Members.Order().SequenceEqual(p.Members.Order()))
                {
                    node.SetAttributeValue("User", string.Join(",", p.Members.Where(id => !directory[id].Group)));
                    node.SetAttributeValue("UserGroups", string.Join(",", p.Members.Where(id => directory[id].Group)));
                }
                if (previous.Permissions.Count == p.Permissions.Count &&
                    previous.Permissions.All(k => p.Permissions.GetValueOrDefault(k.Key, -1) == k.Value)) return;
                var ph = node.Element("PH");
                if (ph == null) { ph = new XElement("PH"); node.Add(ph); }
                foreach (var prm in ph.Elements("PRM").ToArray())
                {
                    string id = (string)prm.Attribute("REF")!;
                    if (previous.Permissions.GetValueOrDefault(id) == p.Permissions.GetValueOrDefault(id)) continue;
                    if (!p.Permissions.TryGetValue(id, out int value)) prm.Remove();
                    else prm.SetAttributeValue("ACT", value);
                }
                var existing = ph.Elements("PRM").Select(n => (string)n.Attribute("REF")!).ToHashSet();
                foreach (var (id, value) in p.Permissions.Where(k => !existing.Contains(k.Key)))
                    ph.Add(new XElement("PRM", new XAttribute("REF", id), new XAttribute("ACT", value)));
                ph.SetAttributeValue("NUM", ph.Elements("PRM").Count());
                string maskField = p.Group ? "Rights" : "UsR";
                if (long.TryParse((string?)node.Attribute(maskField), out long mask))
                {
                    foreach (var target in targets.Values.Where(t => t.PermissionType != null))
                    {
                        if (!PermissionBits.TryGetValue(target.PermissionType!.Value, out int bit)) continue;
                        if (previous.Permissions.GetValueOrDefault(target.Id) == p.Permissions.GetValueOrDefault(target.Id)) continue;
                        if (p.Permissions.GetValueOrDefault(target.Id) is 1 or 2 or 3) mask |= (long)(uint)bit;
                        else mask &= ~((long)bit);
                    }
                    node.SetAttributeValue(maskField, mask);
                }
            }
            if (old.ContainsKey(p.Id)) edits.Add(p.Id, Write);
            else
            {
                var template = root.Descendants("C").FirstOrDefault(n => (string?)n.Attribute("Type") == "UserGroup")
                    ?? throw new InvalidDataException("Create the first group in Config.");
                var group = new XElement("C", new XAttribute("Type", "UserGroup"),
                    new XAttribute("U", p.Id), new XAttribute("Title", p.Name),
                    new XAttribute("Rights", "0"), new XAttribute("User", ""), new XAttribute("UserGroups", ""),
                    new XElement("PH", new XAttribute("NUM", 0)));
                foreach (string key in new[] { "V", "WF" })
                    if (template.Attribute(key) is { } attr) group.SetAttributeValue(key, attr.Value);
                Write(group);
                newGroups.Add(group);
            }
        }
        if (old.Keys.Except(merged.Select(p => p.Id)).Any())
            throw new InvalidDataException("Delete users and groups in Config.");
        // Reject cycles before writing a hierarchy that Config cannot resolve.
        var groups = merged.Where(p => p.Group).ToDictionary(p => p.Id);
        void Visit(string id, HashSet<string> path)
        {
            if (!path.Add(id)) throw new InvalidDataException("User groups cannot contain a cycle.");
            foreach (var child in groups[id].Members.Where(groups.ContainsKey)) Visit(child, path);
            path.Remove(id);
        }
        foreach (var id in groups.Keys) Visit(id, []);
        var result = edits.Count == 0 ? this : RewritePages(new Dictionary<string, Action<XElement>>(), devices: edits);
        if (newGroups.Count == 0) return result;
        var caption = Index.Objects.Values.SingleOrDefault(n => n.Type == "UserGroupCaption")
            ?? throw new InvalidDataException("The Config project has no user group folder.");
        return result.RewritePages(new Dictionary<string, Action<XElement>>(),
            devices: new Dictionary<string, Action<XElement>> { [caption.Id] = n => n.Add(newGroups) });
    }

    public static bool CanSee(string target, SecurityPrincipal principal, SecurityPrincipal[] directory, bool external = false) =>
        Access(target, principal, directory, external) > 0;

    // Remove direct assignments so room and category permissions determine access.
    // A stored restriction would also block grants inherited from those scopes.
    public static SecurityPrincipal[] ResetFunctionPermissions(SecurityPrincipal[] directory, SecurityTarget[] targets)
    {
        var functions = targets.Where(t => t.Kind == "Functions").Select(t => t.Id).ToHashSet();
        return directory.Select(p => p.FullAccess ? p : p with
        {
            Permissions = p.Permissions.Where(k => !functions.Contains(k.Key)).ToDictionary(k => k.Key, k => k.Value)
        }).ToArray();
    }

    public static int ControlAccess(SecurityTarget control, SecurityPrincipal principal,
        SecurityPrincipal[] directory, bool external = false)
    {
        // A stored restriction on either scope blocks the control in the
        // Studio estimate. Native deny encoding still requires Config verification.
        int room = control.RoomTarget is string r ? Access(r, principal, directory, external) : 0;
        int category = control.CategoryTarget is string c ? Access(c, principal, directory, external) : 0;
        if (room < 0 || category < 0) return -1;
        int direct = Access(control.Id, principal, directory, external);
        if (direct < 0) return -1;
        return direct > 0 || room > 0 || category > 0 ? 1 : 0;
    }

    // Positive means allowed, negative means restricted, zero means unset.
    public static int Access(string target, SecurityPrincipal principal, SecurityPrincipal[] directory, bool external = false)
    {
        var visited = new HashSet<string>();
        var pending = new Stack<SecurityPrincipal>();
        pending.Push(principal);
        bool allowed = false;
        while (pending.TryPop(out var p))
        {
            if (!visited.Add(p.Id)) continue;
            int value = p.Permissions.GetValueOrDefault(target);
            // Conservatively treat stored restrictions as inherited in the
            // Studio estimate until the native deny encoding is verified.
            if (value == 16) return -1;
            allowed |= p.FullAccess || value is 1 or 2 or 3 && (value & (external ? 2 : 1)) != 0;
            foreach (var group in directory.Where(g => g.Group && g.Members.Contains(p.Id))) pending.Push(group);
        }
        return allowed ? 1 : 0;
    }
}
