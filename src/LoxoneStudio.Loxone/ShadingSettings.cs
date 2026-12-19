using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// Config v285 native connector keys. Labels and options follow
// https://www.loxone.com/enen/kb/automatic-blinds/#parameters
internal static class ShadingSettings
{
    internal static readonly Dictionary<string, BlockProperty> Fields = new()
    {
        ["TimeEnd"] = new("Opening time", "Travel time from fully closed to fully open. Enter a positive duration.", "s", SignalKind.Duration),
        ["TimeEndDown"] = new("Closing time", "Travel time from fully open to fully closed. Enter a positive duration.", "s", SignalKind.Duration),
        ["Type"] = new("Shading type", "Choose the installed mechanism. This determines which motor and slat adjustments apply.",
            Options: new Dictionary<int, string>
            {
                [0] = "Venetian blinds", [1] = "Roller blinds", [2] = "Curtains · both sides",
                [3] = "Schlotterer Retrolux", [4] = "Curtain · left", [5] = "Curtain · right", [6] = "Awning"
            }),
        ["WP"] = new("Wind alarm position", "Target during a wind alarm. Always closed ignores the door contact. Follow contact opens when the contact is active and closes otherwise.",
            Options: new Dictionary<int, string> { [0] = "Fully open", [1] = "Always closed", [2] = "Follow door/window contact" }),
        ["AutoShadeEnd"] = new("End action", "Action at the scheduled end of automatic shading. A manual interruption skips this action.",
            Options: new Dictionary<int, string> { [0] = "No action", [1] = "Fully open", [2] = "Fully close", [3] = "Horizontal slats" }),
        ["AutMode"] = new("Automatic mode", "Brightness admits more daylight. Cooling blocks more heat. The second choice determines whether automation can start when already closed.",
            Options: new Dictionary<int, string>
            {
                [0] = "Brightness · skip if closed", [1] = "Cooling · skip if closed",
                [2] = "Brightness · even if closed", [3] = "Cooling · even if closed"
            }),
        ["Rdd"] = new("Reference drive down", "When on, every close command runs the full closing time, even if the blind is already closed.",
            Options: new Dictionary<int, string> { [0] = "Off", [1] = "On" }),
        ["MinPulse"] = new("Long press", "Hold a direction button this long for full travel. Zero starts full travel immediately.", "s", Minimum: 0),
        ["DblClk"] = new("Double click", "Maximum interval between two presses for full travel. Zero disables double click.", "s", Minimum: 0),
        ["TimeBlock"] = new("Motor lock", "Pause before the motor can reverse direction.", "s", Minimum: 0),
        ["Back"] = new("Return duration", "Reverse travel needed for horizontal slats. For other mechanisms this sets the slightly open position.", "s", Minimum: 0),
        ["TurnOffset"] = new("Reverse backlash", "Compensates for mechanical play when adjusting slats in the opposite direction.", "s", Minimum: 0),
        ["Deadtime"] = new("Backlash", "Compensates for mechanical play when moving again in the same direction.", "s", Minimum: 0),
        ["MinMove"] = new("Minimum travel", "Shortest motor run for a brief direction command.", "s", Minimum: 0),
        ["Dir"] = new("Direction", "Outward bearing clockwise from north. East is 90°, south 180° and west 270°. Enter −1 for unconfigured.", "°", Minimum: -1, Maximum: 360),
        ["DirTol"] = new("Start tolerance", "Angle from the window bearing where sunlight starts reaching this window.", "°", Minimum: 0, Maximum: 90),
        ["DirTol2"] = new("End tolerance", "Angle from the window bearing where sunlight stops reaching this window.", "°", Minimum: 0, Maximum: 90),
        ["Width"] = new("Slat width", "Width of one slat, used to calculate the automatic tilt.", "mm", Minimum: 0),
        ["Space"] = new("Slat spacing", "Distance between neighboring horizontal slats.", "mm", Minimum: 0),
        ["AutoShadeTime"] = new("Automatic interval", "Time between automatic slat adjustments.", "min", Minimum: 1, Maximum: 180),
        ["SRoff"] = new("Sunrise offset", "Shift the start relative to sunrise. Positive values delay the start.", "min", Minimum: -90, Maximum: 90),
        ["SSoff"] = new("Sunset offset", "Shift the end relative to sunset. Negative values end shading earlier.", "min", Minimum: -90, Maximum: 90),
        ["SO"] = new("SO", "Native Config field with no documented parameter choices. Leave blank to preserve the project value.")
    };

    internal static void Validate(string key, decimal value)
    {
        if (Fields.TryGetValue(key, out var field)) field.Validate(key, value);
    }
}
