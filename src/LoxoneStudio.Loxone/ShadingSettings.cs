using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// Config v285. Use native units and retain any unbound values, including
// version-specific settings without a Def attribute.
internal static class ShadingSettings
{
    internal sealed record Field(string Caption, SignalKind Kind = SignalKind.Number,
        decimal? Minimum = null, decimal? Maximum = null, bool Integral = false);

    internal static readonly Dictionary<string, Field> Fields = new()
    {
        ["TimeEnd"] = new("Opening time", SignalKind.Duration),
        ["TimeEndDown"] = new("Closing time", SignalKind.Duration),
        ["Type"] = new("Shading type", Minimum: 0, Maximum: 6, Integral: true),
        ["WP"] = new("Wind alarm position", Minimum: 0, Maximum: 2, Integral: true),
        ["Rdd"] = new("Reference drive down", Minimum: 0, Maximum: 1, Integral: true),
        ["MinPulse"] = new("Long press · s", Minimum: 0),
        ["DblClk"] = new("Double click · s", Minimum: 0),
        ["TimeBlock"] = new("Motor lock · s", Minimum: 0),
        ["Back"] = new("Return duration · s", Minimum: 0),
        ["TurnOffset"] = new("Reverse backlash · s", Minimum: 0),
        ["Deadtime"] = new("Backlash · s", Minimum: 0),
        ["MinMove"] = new("Minimum travel · s", Minimum: 0),
        ["Dir"] = new("Direction · °", Minimum: -1, Maximum: 360),
        ["DirTol"] = new("Start tolerance · °", Minimum: 0, Maximum: 90),
        ["DirTol2"] = new("End tolerance · °", Minimum: 0, Maximum: 90),
        ["Width"] = new("Slat width · mm", Minimum: 0),
        ["Space"] = new("Slat spacing · mm", Minimum: 0),
        ["AutoShadeEnd"] = new("End action", Minimum: 0, Maximum: 3, Integral: true),
        ["AutMode"] = new("Automatic mode", Minimum: 0, Maximum: 3, Integral: true),
        ["AutoShadeTime"] = new("Automatic interval · min", Minimum: 1),
        ["SRoff"] = new("Sunrise offset · min"),
        ["SSoff"] = new("Sunset offset · min"),
        ["SO"] = new("SO")
    };

    internal static void Validate(string key, decimal value)
    {
        if (!Fields.TryGetValue(key, out var field)) return;
        if (value < field.Minimum || value > field.Maximum || field.Integral && decimal.Truncate(value) != value ||
            field.Kind == SignalKind.Duration && value <= 0)
            throw new InvalidDataException($"Invalid {field.Caption} ({key}) value {value}.");
    }
}
