namespace LoxoneStudio.Loxone;

public sealed record HardwareDelta(string Category, string Item, string Detail, bool Conflict = false);
public sealed record HardwareSyncPlan(SubgraphProgram Program, HardwareDelta[] Changes)
{
    public bool CanApply => !Changes.Any(c => c.Conflict);
}

public static class HardwareSync
{
    // Match immutable IDs. A title alone never authorizes switching an endpoint.
    public static HardwareSyncPlan Compare(NativeProject previous, NativeProject next, SubgraphProgram document)
    {
        if (next.Index.FormatVersion != previous.Index.FormatVersion || next.Index.Problems.Count != 0)
            throw new InvalidDataException("Reload a compatible project with valid references.");
        var program = SubgraphProgram.Parse(document.ToJson());
        var changes = new List<HardwareDelta>();
        var before = previous.Hardware.Channels.ToDictionary(c => c.Id);
        var after = next.Hardware.Channels.ToDictionary(c => c.Id);
        var pages = previous.Index.Pages.ToLookup(p => p.Title);
        var newPages = next.Index.Pages.ToDictionary(p => p.Id);
        var outputs = new HashSet<string>();
        var renames = new Dictionary<(string Function, string Instance), string>();
        static string Describe(HardwareChannel c) =>
            $"{c.Type} · {c.Title} · {(c.Input ? "input" : "output")} · {(c.Analog ? "analog" : "digital")}";
        foreach (var (id, old) in before)
        {
            if (!after.TryGetValue(id, out var updated)) changes.Add(new("Removed", old.Title, Describe(old)));
            else if (old != updated) changes.Add(new("Changed", old.Title, Describe(old) + " → " + Describe(updated)));
        }
        foreach (var channel in after.Values.Where(c => !before.ContainsKey(c.Id)))
            changes.Add(new("New", channel.Title, Describe(channel)));

        var result = new List<PageCall>();
        foreach (var original in program.Instances)
        {
            var call = original;
            void Conflict(string pin, string why) => changes.Add(new("Conflict", $"{call.DisplayName} {pin}", why, true));
            if (pages[call.Page].Count() != 1 || !newPages.TryGetValue(pages[call.Page].Single().Id, out var page) ||
                string.IsNullOrWhiteSpace(page.Title) || next.Index.Pages.Count(p => p.Title == page.Title) != 1)
            {
                Conflict("", "The original page is missing or ambiguous.");
                result.Add(call);
                continue;
            }
            if (page.Title != call.Page)
            {
                changes.Add(new("Page renamed", call.Page, page.Title));
                call = call with { Page = page.Title };
                renames[(original.Function, original.DisplayName)] = call.DisplayName;
            }
            if (call.Anchor is { } anchor && (!next.Index.Objects.TryGetValue(anchor.Id, out var block) ||
                block.ParentId != page.Id || block.Type != previous.Index.Objects.GetValueOrDefault(anchor.Id)?.Type))
                Conflict("", "The native repeat anchor changed.");

            void Check(Dictionary<string, Binding> map, bool input)
            {
                foreach (var (name, old) in map.ToArray())
                {
                    var slot = previous.Hardware.Slot(page.Id, input, old);
                    string? id = old.DeviceId ?? slot?.ReferenceId;
                    if (id == null || !before.TryGetValue(id, out var known) || !after.TryGetValue(id, out var channel) ||
                        channel.Input != input || channel.Type != old.Type || known.Analog != channel.Analog)
                    {
                        Conflict(name, "Missing, ambiguous or incompatible device.");
                        continue;
                    }
                    if (!input && !outputs.Add(id)) Conflict(name, "Several bindings claim this output.");
                    if (old.Id != null && slot == null)
                    {
                        Conflict(name, "Missing original reference.");
                        continue;
                    }
                    if (slot != null)
                    {
                        var replacement = next.Index.Objects.GetValueOrDefault(slot.Id);
                        if (replacement == null || replacement.ParentId != page.Id || replacement.Type != slot.Type ||
                            replacement.ReferenceId != slot.ReferenceId || next.Hardware.Port(slot.Id, old.Pin) == null)
                        {
                            Conflict(name, "Reference was removed, moved or retargeted in Config.");
                            continue;
                        }
                    }
                    var binding = old with { Id = slot?.Id, DeviceId = id };
                    if (!next.Hardware.Choices(page.Title, input, binding)
                        .Any(c => c.Selected && c.Unavailable == null))
                        Conflict(name, "The selected endpoint is unavailable or already assigned.");
                    else
                    {
                        map[name] = binding;
                        if (old != binding) changes.Add(new("Pinned", call.DisplayName + " · " + name, Describe(channel)));
                    }
                }
            }
            Check(call.Inputs, true);
            Check(call.Outputs, false);
            result.Add(call);
        }
        var updatedProgram = program with
        {
            Instances = result,
            Scenarios = program.Scenarios?.ToDictionary(p => p.Key, p => p.Value.Instance is string instance &&
                renames.TryGetValue((p.Value.Function, instance), out var name) ? p.Value with { Instance = name } : p.Value)
        };
        if (result.Count > 0 && !changes.Any(c => c.Conflict))
        {
            try { SubgraphCompiler.Compile(next, updatedProgram); }
            catch (InvalidDataException ex) { changes.Add(new("Conflict", "Compile check", ex.Message, true)); }
        }
        return new(updatedProgram, changes.ToArray());
    }
}
