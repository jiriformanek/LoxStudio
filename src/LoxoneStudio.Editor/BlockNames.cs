namespace LoxoneStudio.Editor;

internal static class BlockNames
{
    internal static string Display(string type) => type switch
    {
        "AutoJalousie" => "Automatic Shading",
        "CentralShade" => "Central Shading",
        "IRoomcontrol" => "Room Controller · Gen 1",
        "HeatIRoomController2" => "Intelligent Room Controller",
        "HVACController" => "Heating and Cooling Controller",
        "DigitalDayTimer" => "Digital weekly timer",
        "AppSwitch" => "App switch",
        "AppPulse" => "App push button",
        "AlarmClock" => "Alarm Clock",
        "PulseAt" => "Pulse At",
        "PresenceDetector" => "Presence Detector",
        "PulseGen" => "Pulse Generator",
        "CentralMusic" => "Central Audio",
        "IfElse" => "If / Else · Boolean",
        "NumberIfElse" => "If / Else · Number",
        "ExecIfElse" => "If / Else · Execution",
        "IfNumberEquals" => "If / Else · Number equals",
        Loxone.MappingExpansion.NativeType => "Expand Mapping",
        Loxone.ArrayReduction.NativeType => "Any True",
        _ => type
    };

    internal static string Search(string type) => type is "AutoJalousie" or "CentralShade"
        ? $"{Display(type)} {type} blinds shades shutters žaluzie stínění" :
        type is "IRoomcontrol" or "HeatIRoomController2" or "HVACController"
            ? $"{Display(type)} {type} heating thermostat HVAC heat cooling teplota topení" :
        Loxone.Primitive.IsChoice(type) ? $"{Display(type)} {type} compile time if else" :
        Display(type) == type ? type : $"{type} {Display(type)}";

    internal static string Title(string type, string id, string? label)
    {
        if (label != null) return label;
        if (type is not ("AutoJalousie" or "CentralShade") ||
            !id.StartsWith(type, StringComparison.OrdinalIgnoreCase) || !id[type.Length..].All(char.IsDigit)) return id;
        return Display(type) + (id.Length > type.Length ? " " + id[type.Length..] : "");
    }
}
