using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

internal static class NativeProperties
{
    internal static readonly BlockProperty Max = new("Selectable outputs",
        "Highest output available to the selection inputs. The app can also select labeled outputs.",
        Options: Enumerable.Range(1, 8).ToDictionary(n => n, n => n.ToString()));
    internal static readonly BlockProperty Mode = new("All-off selection",
        "Choose whether the next and previous inputs can select the all-off state.",
        Options: new Dictionary<int, string> { [0] = "Include all-off", [1] = "Skip all-off" });
    internal static readonly BlockProperty Pulse = new("Pulse duration", "How long Q stays on after the scheduled time.",
        "s", SignalKind.Duration);
    internal static BlockProperty? Setting(string type, string key) => (type, key) switch
    {
        ("AutoJalousie", _) => ShadingSettings.Fields.GetValueOrDefault(key),
        _ => ControllerSettings.Find(type, key)
    };

    internal static bool Daily(XElement node) => (string?)node.Attribute("Typ") is null or "0" &&
        int.TryParse((string?)node.Attribute("Sec") ?? "0", out int seconds) && seconds is >= 0 and < 86400;

    internal static void Apply(XElement node, string key, string value)
    {
        switch ((string?)node.Attribute("Type"))
        {
            case "Radio" when key is ['T', >= '1' and <= '9']:
                if (value.Any(char.IsControl)) throw new InvalidDataException("Enter a single line for each radio label.");
                node.SetAttributeValue(key, value.Length == 0 ? null : XmlConvert.VerifyXmlChars(value));
                break;
            case "PulseAt" when key == "Sec" && Daily(node):
                if (!TimeOnly.TryParseExact(value, ["HH:mm", "HH:mm:ss", "H:mm", "H:mm:ss"],
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                    throw new InvalidDataException("Enter a time between 00:00:00 and 23:59:59.");
                node.SetAttributeValue("Sec", (int)time.ToTimeSpan().TotalSeconds);
                break;
            default:
                throw new InvalidDataException($"Unsupported setting {key}. Check the original Config block.");
        }
    }
}
