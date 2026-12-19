namespace LoxoneStudio.Loxone;

public sealed record PermissionPath(SecurityPrincipal[] Principals, bool Cycle = false);

public sealed partial class NativeProject
{
    // Enumerate each membership route separately, including diamonds in the
    // group hierarchy. Bound pathological projects and report truncation.
    public static (PermissionPath[] Paths, bool Truncated) PermissionPaths(SecurityPrincipal selected,
        SecurityPrincipal[] directory)
    {
        var parents = directory.Where(p => p.Group)
            .SelectMany(g => g.Members.Select(id => (id, group: g)))
            .GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.Select(x => x.group).ToArray());
        var paths = new List<PermissionPath>();
        bool truncated = false;
        void Visit(SecurityPrincipal current, List<SecurityPrincipal> path)
        {
            if (paths.Count >= 500 || path.Count >= 64) { truncated = true; return; }
            if (path.Any(p => p.Id == current.Id))
            {
                paths.Add(new([.. path, current], true));
                return;
            }
            path.Add(current);
            paths.Add(new(path.ToArray()));
            foreach (var parent in parents.GetValueOrDefault(current.Id) ?? []) Visit(parent, path);
            path.RemoveAt(path.Count - 1);
        }
        Visit(selected, []);
        return (paths.ToArray(), truncated);
    }

    public static string PermissionValue(int? raw) => raw switch
    {
        null or 0 => "Unset",
        1 => "Internal (1)",
        2 => "External (2)",
        3 => "Both (3)",
        16 => "Restricted (16)",
        _ => $"Unknown ({raw})"
    };
}
