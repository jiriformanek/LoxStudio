using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// Values are read from the exact pins selected by the native emitter, before
// it writes the probe values into the private page copy.
internal sealed class ParameterImport
{
    internal Dictionary<(string Path, string Setting), string> Origins { get; } = [];
    private readonly Dictionary<string, JsonElement> recovered = [];

    internal void Observe(NativeNode node, string key, XElement pin)
    {
        string location = $"{node.Path}.{key}";
        if (key == "Input2" && pin.Elements("In").Any() && !Origins.ContainsKey((node.Path, key))) return;
        if (pin.Elements("In").Any())
            throw new InvalidDataException($"{location} is driven by another signal.");
        JsonElement value;
        if (key == "Remanence")
        {
            bool flag = (string?)pin.Attribute("Inv") switch
            {
                "true" => true,
                "false" or null => false,
                _ => throw new InvalidDataException($"Unsupported remanence at {location}.")
            };
            value = JsonSerializer.SerializeToElement(flag);
        }
        else
        {
            bool number = Primitive.Get(node.NativeType).Parameters[key].Type == Core.SignalKind.Number;
            if (!decimal.TryParse((string?)pin.Attribute("Def"), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var seconds) || !number && seconds <= 0)
                throw new InvalidDataException($"Missing or invalid {(number ? "number" : "duration")} at {location}.");
            value = JsonSerializer.SerializeToElement(seconds);
        }

        if (!Origins.TryGetValue((node.Path, key), out var name))
        {
            if (!JsonElement.DeepEquals(node.Settings[key], value))
                throw new InvalidDataException($"Config differs from the fixed value at {location}.");
            return;
        }
        if (!recovered.TryAdd(name, value) && !JsonElement.DeepEquals(recovered[name], value))
            throw new InvalidDataException($"Config has conflicting values for {name} at {location}.");
    }

    internal PageCall Complete(PageCall call, Subgraph function)
    {
        var args = new Dictionary<string, JsonElement>(call.Args);
        foreach (var (name, value) in recovered)
        {
            if (args.TryGetValue(name, out var existing))
            {
                if (!JsonElement.DeepEquals(existing, value))
                    throw new InvalidDataException($"Config has {name} = {value.GetRawText()}. Clear its override to import.");
                continue;
            }
            var fallback = function.Parameters[name].Default;
            if (fallback.ValueKind == JsonValueKind.Undefined || !JsonElement.DeepEquals(fallback, value))
                args.Add(name, value);
        }
        foreach (var (name, p) in function.Parameters)
            if (p.Default.ValueKind == JsonValueKind.Undefined && !args.ContainsKey(name))
                throw new InvalidDataException($"No native setting supplies required parameter {name}.");
        return call with { Args = args };
    }
}
