using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

// Project the current compiled preview, including page edits and generated calls.
// Each row represents one local reference, even if its signal fans out.
internal sealed record PlanBinding(string Reference, string Page, string Name, string Device, string Type,
    string DeviceId, bool Input, string[] Pins)
{
    internal bool Virtual => Type.StartsWith("Virtual", StringComparison.Ordinal);
    internal string Route => Pins.Length == 0 ? "No logic wire" : string.Join(", ", Pins);
    internal string Caption => Input ? $"{Name} → {Route}" : $"{Route} → {Name}";
}

internal sealed record PlanBindings(PlanBinding[] Rows)
{
    internal int Inputs => Rows.Count(r => r.Input && r.Pins.Length > 0);
    internal int Outputs => Rows.Count(r => !r.Input && r.Pins.Length > 0);
    internal string Summary => $"{Inputs} IN   {Outputs} OUT";
    internal string Hint => string.Join("\n", Rows.Take(10).Select(r => r.Caption)) +
        (Rows.Length > 10 ? $"\n+ {Rows.Length - 10} more" : "");

    internal static Func<StudioPage, PlanBindings> From(PageProjection preview, bool includeInputMemories = false)
    {
        var index = preview.Build.Project.Index;
        var inputs = index.Connections.ToLookup(c => c.Source.ObjectId);
        var outputs = index.Connections.ToLookup(c => c.Target.ObjectId);
        // Config reuses I/O reference blocks for internal logic and system values.
        // Only count device and virtual channels on the hardware overlay.
        static bool Channel(string type) => type is not ("Memory" or "Constant" or "Daylight" or "Mode" or
            "SysVar" or "Tracker" or "WeatherData") && !type.StartsWith("Impulse", StringComparison.Ordinal);
        var references = index.Objects.Values.Where(o => o.ParentId != null && o.ReferenceId != null &&
            preview.Build.Project.Routes?.Helpers.Contains(o.Id) != true &&
            o.Type is "InputRef" or "OutputRef" or "OutputRefLM" && (Channel(index.Objects[o.ReferenceId].Type) ||
                includeInputMemories && o.Type == "InputRef" && index.Objects[o.ReferenceId].Type == "Memory"))
            .ToLookup(o => o.ParentId!);
        var aliases = new Dictionary<(string Pin, bool Output), string>();
        foreach (var call in preview.Calls.Values.SelectMany(c => c))
        {
            foreach (var (name, pins) in call.Inputs)
                foreach (var pin in pins) aliases[(pin, false)] = call.Name + " · " + name;
            foreach (var (name, pins) in call.Outputs)
                foreach (var pin in pins)
                    aliases[(pin, true)] = call.Name + " · " + (call.Graph.WindowOutputs.GetValueOrDefault(name) ?? name);
        }
        string PinName(Connector pin, bool output)
        {
            if (aliases.TryGetValue((pin.Id, output), out var alias)) return alias;
            var block = index.Objects[pin.ObjectId];
            return BlueprintCanvas.BlockTitle(index, block) + " · " + pin.Key;
        }
        PlanBinding Read(NativeObject slot)
        {
            var device = index.Objects[slot.ReferenceId!];
            bool input = slot.Type == "InputRef";
            var pins = (input ? inputs[slot.Id].Select(c => c.Target) : outputs[slot.Id].Select(c => c.Source))
                .Where(pin => pin.ObjectId != device.Id).Select(pin => PinName(pin, !input)).Distinct().Order().ToArray();
            string title = string.IsNullOrWhiteSpace(device.Title) ? device.Type : device.Title;
            return new(slot.Id, index.Objects[slot.ParentId!].Title,
                string.IsNullOrWhiteSpace(slot.Title) ? title : slot.Title, title, device.Type,
                device.Id, input, pins);
        }
        var cache = new Dictionary<string, PlanBindings>();
        return room =>
        {
            if (!cache.TryGetValue(room.Id, out var bindings))
                cache[room.Id] = bindings = new(room.Sections.Keys.SelectMany(page => references[page])
                    .Select(Read).OrderBy(r => r.Pins.Length == 0).ThenByDescending(r => r.Input)
                    .ThenBy(r => r.Name).ThenBy(r => r.Reference).ToArray());
            return bindings;
        };
    }
}
