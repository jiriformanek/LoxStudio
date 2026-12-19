using System.Globalization;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// A single contract for display, editing and native validation. Discrete
// settings declare their Config codes explicitly. Missing means inherited.
internal sealed record BlockProperty(string Caption, string Help, string Unit = "",
    SignalKind Kind = SignalKind.Number, decimal? Minimum = null, decimal? Maximum = null,
    IReadOnlyDictionary<int, string>? Options = null)
{
    internal string Format(string value)
    {
        if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
        {
            if (Options != null && n is >= int.MinValue and <= int.MaxValue && n == decimal.Truncate(n))
                return Options.GetValueOrDefault((int)n) ?? $"Config value {value}";
            return Unit switch { "" => value, "°" => value + Unit, _ => value + " " + Unit };
        }
        return value;
    }

    internal string Hint(string key)
    {
        string range = (Minimum, Maximum) switch
        {
            ({ } low, { } high) => $"{low} to {high}",
            ({ } low, null) => $"Minimum {low}",
            (null, { } high) => $"Maximum {high}",
            _ => ""
        };
        return Help + "\n" + key + (range.Length == 0 ? "" : "   ·   " + range) +
            (Unit.Length > 0 ? "   ·   " + Unit : "");
    }

    internal void Validate(string key, decimal value)
    {
        if (value < Minimum || value > Maximum || Kind == SignalKind.Duration && value <= 0 ||
            Options != null && (value is < int.MinValue or > int.MaxValue || decimal.Truncate(value) != value ||
                !Options.ContainsKey((int)value)))
            throw new InvalidDataException($"Invalid {Caption} ({key}) value {value}.");
    }
}
