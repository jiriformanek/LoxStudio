namespace LoxoneStudio.Loxone;

// A value describes a signal on the local blueprint. Do not equate device
// action IDs, screen names or similar-looking states with connector IDs.
internal sealed class LiveBindings
{
    private readonly Dictionary<string, string> drivers;
    private readonly Dictionary<string, Guid> automatic = [];
    private readonly Dictionary<string, Guid> manual = [];
    internal string? Warning { get; }

    internal LiveBindings(IEnumerable<(string From, string To)> wires, Dictionary<string, Guid> states)
    {
        // Never propagate an arbitrary driver onto a multi-source input.
        drivers = wires.GroupBy(w => w.To).Where(g => g.Count() == 1 && !states.ContainsKey(g.Key))
            .ToDictionary(g => g.Key, g => g.Single().From);
        automatic = states;
    }

    internal LiveBindings(NativeProject project, SubgraphProgram program, PageGraph expanded, ISet<Guid> published)
    {
        var instance = expanded.Instance;
        var graph = program.Functions[instance.Function];
        drivers = graph.Wires.ToDictionary(w => w.To, w => w.From);
        try
        {
            var pages = project.Index.Pages.Where(p => p.Title == instance.Page).ToArray();
            if (pages.Length != 1) throw new InvalidDataException("No unique page.");
            var id = pages[0].Id;
            var resolved = WiredRoutes.Resolve(project, id, expanded);
            NativeEmitter.Emit(project.CopyPage(id), project.Index, resolved, [], observeSource: (path, connector) =>
            {
                if (!path.StartsWith("root.", StringComparison.Ordinal) || !project.Index.Connectors.ContainsKey(connector)) return;
                if (LiveStates.TryId(connector, out var guid) && published.Contains(guid))
                    automatic[path[5..]] = guid;
            });

            // Reference connectors are distinct from the hardware pins.
            // Only follow an actual single link to the bound device.
            foreach (var (key, binding) in instance.Inputs)
            {
                var slot = project.Hardware.Slot(id, true, binding);
                if (slot?.ReferenceId == null || binding.DeviceId != null && slot.ReferenceId != binding.DeviceId) continue;
                string input = binding.Pin == "AQ" ? "AI" : "I";
                if (project.Hardware.Port(slot.Id, input) is not { } pin) continue;
                var links = project.Hardware.Drivers(pin.Id).ToArray();
                if (links.Length == 1 && links[0].Source.ObjectId == slot.ReferenceId &&
                    LiveStates.TryId(links[0].Source.Id, out var state) && published.Contains(state))
                    automatic.TryAdd("in." + key, state);
            }
        }
        catch (InvalidDataException)
        {
            automatic.Clear();
            Warning = "Could not match this instance. Link published values manually.";
        }
    }

    private string Source(string pin) => drivers.GetValueOrDefault(pin, pin);
    internal Guid? State(string pin)
    {
        string key = Source(pin);
        return manual.TryGetValue(key, out var id) || automatic.TryGetValue(key, out id) ? id : null;
    }

    internal void RestoreLinks(LiveBindings previous, Func<string, bool> exists)
    {
        foreach (var (pin, id) in previous.manual)
            if (exists(pin) && Source(pin) == pin) manual[pin] = id;
    }

    internal bool IsManual(string pin) => manual.ContainsKey(Source(pin));

    internal void Link(string pin, Guid? id)
    {
        if (id.HasValue) manual[Source(pin)] = id.Value;
        else manual.Remove(Source(pin));
    }

    internal Dictionary<string, LiveValue> Overlay(IReadOnlyDictionary<Guid, LiveValue> values)
    {
        var result = new Dictionary<string, LiveValue>();
        foreach (var path in automatic.Keys.Concat(manual.Keys).Concat(drivers.Keys))
            if (State(path) is Guid id && values.TryGetValue(id, out var value)) result[path] = value;
        return result;
    }
}
