using System.IO;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal sealed record PickRow(string Name, string Subtitle, string Kind, string Status, string Detail,
    HardwareChoice? Option = null)
{
    public bool Enabled => Option?.Unavailable == null;
    public string Icon => Option == null ? "\uE7C3" : Option.Channel.Virtual ? "\uE774" :
        Option.Channel.Input ? "\uE72A" : "\uE72B";
    public string Color => Option?.Channel.Virtual == true ? "#BEA4FC" : "#69E6C6";
}

internal static class HardwareSelection
{
    internal static readonly string[] FiltersForChannels = ["All", "On page", "Virtual", "Non-virtual", "Available"];

    // The sample's native IDs share the same suffix even across different relays.
    internal static string ShortId(string id) => id.Length > 18 && id[8] == '-' ? id[9..18] : id;
    internal static string DisplayName(HardwareChannel channel) =>
        string.IsNullOrWhiteSpace(channel.Title) ? $"{channel.Type} {ShortId(channel.Id)}" : channel.Title;

    internal static PickRow[] Filter(IReadOnlyList<PickRow> rows, string filter, string text) =>
        rows.Where(r => (filter switch
        {
            "Virtual" => r.Option?.Channel.Virtual == true,
            "Non-virtual" => r.Option?.Channel.Virtual == false,
            "On page" => r.Option?.Local == true,
            "Available" => r.Enabled,
            _ => true
        }) && r.Detail.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

    internal static PickRow[] Channels(NativeProject original, SubgraphProgram program, PageCall call,
        string name, bool input)
    {
        var map = input ? call.Inputs : call.Outputs;
        var current = map.GetValueOrDefault(name);
        var catalog = original.Hardware;
        var used = new HashSet<string>();
        foreach (var other in program.Instances)
        {
            if (input && other != call) continue;
            foreach (var pair in input ? other.Inputs : other.Outputs)
            {
                if (other == call && pair.Key == name) continue;
                if (pair.Value.DeviceId != null) used.Add(pair.Value.DeviceId);
                else if (original.Index.Pages.Count(p => p.Title == other.Page) == 1 &&
                    catalog.Choices(other.Page, input, pair.Value).FirstOrDefault(c => c.Selected) is { } choice)
                    used.Add(choice.Channel.Id);
            }
        }
        var graph = program.Functions.GetValueOrDefault(call.Function);
        var signal = (input ? graph?.Inputs : graph?.Outputs)?.GetValueOrDefault(name);
        return catalog.Choices(call.Page, input, current).Select(option =>
        {
            var c = option.Channel;
            var row = used.Contains(c.Id) ? option with { Unavailable = "Bound in graph" } : option;
            if (signal == Core.SignalKind.Number && (!c.Analog || row.Binding.Pin != (input ? "AQ" : "AI")))
                row = row with { Unavailable = "Analog required" };
            if (signal == Core.SignalKind.Execution) row = row with { Unavailable = "Use Event or Pulse" };
            string detail = $"{c.Title}  ·  {c.Type}\nDevice   {c.Id}";
            if (row.Local && row.Binding.Id != null) detail += "\nReference   " + row.Binding.Id;
            string identity = row.Local && row.Binding.Id != null && row.Binding.Id != current?.Id
                ? "ref " + ShortId(row.Binding.Id) : ShortId(c.Id);
            return new PickRow(DisplayName(c), $"{(c.Analog ? "Analog" : "Digital")}   ·   {row.Binding.Pin}   ·   {identity}",
                c.Type, row.Unavailable ?? (row.Selected ? "Current" : row.Local ? "On this page" : "Available"), detail, row);
        }).ToArray();
    }

    internal static void Apply(HardwareCatalog catalog, PageCall call, string name, bool input, HardwareChoice result)
    {
        if (result.Unavailable != null || result.Channel.Input != input)
            throw new InvalidDataException("This hardware channel cannot be selected for that port.");
        var map = input ? call.Inputs : call.Outputs;
        // Pin other implicit selections before two devices of the same type share a page.
        foreach (var (key, binding) in map.ToArray())
            if (key != name && binding.Id == null && binding.DeviceId == null &&
                catalog.Choices(call.Page, input, binding).FirstOrDefault(c => c.Selected) is { } other)
                map[key] = other.Binding;
        map[name] = result.Binding;
    }
}
