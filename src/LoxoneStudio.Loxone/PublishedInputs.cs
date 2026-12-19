using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

internal sealed record PublishedInputBinding(string Publication, SignalKind Type);

internal static class PublishedInputs
{
    internal static Dictionary<string, PublishedInputBinding> Resolve(Subgraph definition,
        Dictionary<string, string>? overrides, Func<string, bool> wired)
    {
        var defaults = definition.PublishedInputs ?? [];
        if (overrides?.Keys.Any(k => !defaults.ContainsKey(k)) == true)
            throw new InvalidDataException("A published input override no longer belongs to this function.");
        var result = new Dictionary<string, PublishedInputBinding>();
        foreach (var (name, publication) in defaults)
        {
            if (string.IsNullOrWhiteSpace(publication)) throw new InvalidDataException($"Choose a publication for {name}.");
            if (!definition.Inputs.TryGetValue(name, out var type) || type is not (SignalKind.Boolean or SignalKind.Number))
                throw new InvalidDataException($"Published input {name} must be Boolean or Number.");
            var selected = overrides?.GetValueOrDefault(name) ?? publication;
            if (!wired(name) && selected.Length > 0) result.Add(name, new(selected, type));
        }
        return result;
    }

    internal static bool IsWired(PageCall call, string input) =>
        call.Inputs.ContainsKey(input) || call.WiredInputs?.Contains(input) == true;

    internal static bool IsDefault(Subgraph definition, string input, Dictionary<string, string>? overrides) =>
        definition.PublishedInputs?.ContainsKey(input) == true && overrides?.GetValueOrDefault(input) != "";
}
