using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// Config 285. Omitted values belong to the controller. In particular a zero
// delay often disables a feature and must not be treated as an empty setting.
internal static class ControllerSettings
{
    private static readonly Dictionary<string, Dictionary<string, BlockProperty>> Catalog = Build();

    internal static BlockProperty? Find(string type, string key) => Catalog.GetValueOrDefault(type)?.GetValueOrDefault(key);

    internal static Dictionary<string, Parameter> Parameters(string type) =>
        Catalog.GetValueOrDefault(type)?.ToDictionary(p => p.Key, p => new Parameter(p.Value.Kind)
            { Inherit = true, NativeSetting = type + "." + p.Key }) ?? [];

    private static Dictionary<string, Dictionary<string, BlockProperty>> Build()
    {
        var result = new Dictionary<string, Dictionary<string, BlockProperty>>();
        Dictionary<string, BlockProperty> Group(string type) => result[type] = [];
        static BlockProperty Temperature(string title, string hint) => new(title, hint, "°C");
        static BlockProperty Seconds(string title, string hint) => new(title, hint, "s", Minimum: 0);
        static BlockProperty Percent(string title, string hint) => new(title, hint, "%", Minimum: 0, Maximum: 100);
        static BlockProperty Choice(string title, string hint, int start, params string[] labels) =>
            new(title, hint, Options: labels.Select((label, i) => (label, i)).ToDictionary(x => start + x.i, x => x.label));
        static BlockProperty Toggle(string title, string hint) => Choice(title, hint, 0, "Off", "On");

        // https://www.loxone.com/enen/kb/intelligent-room-controller/
        foreach (var type in new[] { "IRoomcontrol", "HeatIRoomController2" })
        {
            var f = Group(type);
            bool second = type == "HeatIRoomController2";
            if (second)
            {
                f["AMode"] = Choice("Operating mode", "Scheduled or fixed target, with heating, cooling or both.", -1,
                    "Off", "Schedule · both", "Schedule · heating", "Schedule · cooling", "Fixed · both", "Fixed · heating", "Fixed · cooling");
                f["inFan"] = Choice("Fan speed", "Fan setting when the input is unwired.", 0,
                    "Off", "Auto", "Silent", "Very low", "Low", "Medium", "High", "Very high");
                f["inAirDir"] = Choice("Air direction", "Vertical airflow setting for a compatible unit.", 1,
                    "Auto", "Position 1", "Position 2", "Position 3", "Position 4", "Position 5", "Swing", "No swing");
            }
            f["TComfort"] = Temperature("Heating comfort", "Target room temperature during heating comfort periods.");
            f["TComfortC"] = Temperature("Cooling comfort", "Target room temperature during cooling comfort periods.");
            if (second)
            {
                f["TComfortHC"] = Temperature("Combined comfort", "Target when the controller uses a single comfort temperature.");
                f["TDiff"] = new("Comfort tolerance", "Allowed deviation from the shared comfort target.", "°C", Minimum: .5m, Maximum: 5);
                f["TShadeHeat"] = Temperature("Shading while heating", "Room temperature above which shading is requested during heating.");
                f["TShadeCool"] = Temperature("Shading while cooling", "Room temperature above which shading is requested during cooling.");
                f["TSaveL"] = new("Eco heating offset", "Subtract from heating comfort to get the eco target.", "°C", Minimum: .5m);
                f["TSaveU"] = new("Eco cooling offset", "Add to cooling comfort to get the eco target.", "°C", Minimum: .5m);
                f["TExcess"] = new("Surplus offset", "Target adjustment when surplus heating or cooling is available.", "°C", Minimum: 0);
                f["TPWM"] = new("PWM interval", "Length of a full on/off cycle. Zero lets the controller choose.", "min", Minimum: 0, Maximum: 1440);
                f["TWin"] = Seconds("Window delay", "Delay after a door or window opens before switching to protection mode.");
            }
            else
            {
                f["TParty"] = Temperature("Party offset", "Temperature adjustment for party mode.");
                f["TMore"] = Temperature("Additional offset", "Temperature adjustment for the additional comfort setting.");
                f["TimeMoveC"] = new("Cooling valve exercise", "Maximum idle period for the cooling valve.", "d", Minimum: 0);
            }
            f["TSave"] = new("Eco offset", "Temperature difference from the comfort target in economy mode.", "°C", Minimum: 0);
            f["TDeepSleep"] = Temperature("Frost protection", "Lower temperature limit during building protection.");
            f["TMax"] = Temperature("Heat protection", "Upper temperature limit during building protection.");
            f["TimeMove"] = new("Valve exercise", "Maximum idle period before exercising the valve. Zero disables it.", "d", Minimum: 0);
            f["TimeC"] = Seconds("Comfort extension", "Keep comfort active after the comfort signal ends.");
            f["TimeS"] = Seconds("Eco extension", "Continue economy mode after its input turns off.");
            f["TimeMv"] = Seconds("Presence extension", "Keep comfort active after the presence signal ends.");
            f["THCelvin"] = new("Heating time", "Time to warm the room by one degree.", "min/°C", Minimum: 0);
            f["TCCelvin"] = new("Cooling time", "Time to cool the room by one degree.", "min/°C", Minimum: 0);
        }

        var hvac = Group("HVACController");
        hvac["Mode"] = Choice("Heating and cooling", "Select which room demands this controller can serve.", -1,
            "Off", "Automatic", "Heating only", "Cooling only");
        hvac["Average"] = Choice("Outdoor temperature", "Choose the outdoor temperature used for the heating and cooling limits.", 0,
            "Disabled", "Last 48 hours", "Next 48 hours", "Current temperature");
        hvac["TimePump"] = new("Minimum runtime", "Minimum time before standby or switching modes.", "min", Minimum: 0);
        hvac["TimeFilter"] = new("Filter reminder", "Days between filter changes. Zero disables the reminder.", "d", Minimum: 0);
        hvac["TimeAddional"] = new("Second stage delay", "Wait before activating the second stage.", "min", Minimum: 0);
        hvac["OnThreshold"] = Percent("Switch-on threshold", "Demand required to switch on the controller.");
        hvac["TempLimitH"] = Temperature("Heating limit", "Outdoor temperature limit for heating.");
        hvac["TempLimitC"] = Temperature("Cooling limit", "Outdoor temperature limit for cooling.");
        hvac["FanDelay"] = Seconds("Fan delay", "Delay for the fan output.");
        hvac["ValveDelay"] = Seconds("Valve delay", "Wait for valves to move.");
        hvac["TimePulseOn"] = Seconds("Pulse on", "On interval in pulsed operation.");
        hvac["TimePulseOff"] = new("Pulse off", "Off interval in pulsed operation.", "s", Minimum: 180);
        hvac["PulseThreshold"] = Percent("Pulse threshold", "Demand threshold for pulsed operation.");
        hvac["TempAdditional"] = Temperature("Additional heating", "Temperature threshold for the additional heating source.");
        hvac["TempMin"] = Temperature("Minimum temperature", "Lower outdoor temperature limit.");

        var light = Group("LightController2");
        light["BrightnessLimit"] = new("Brightness threshold", "Brightness limit used for automatic lighting.", "lx", Minimum: 0);
        light["MoveOn"] = Seconds("Motion hold", "How long motion-activated lighting remains on.");
        light["MoveIgnore"] = Seconds("Ignore motion", "Ignore new movement after a manual switch-off.");
        light["MoveTimeout"] = Seconds("Manual operation timeout", "Automatic switch-off after manual operation. Zero disables this timeout.");
        light["MoveScene"] = new("Motion mood", "Native mood number selected on movement.", Minimum: 0);
        light["Step"] = Percent("Dimming step", "Brightness change per dimming step.");
        light["Steptime"] = Seconds("Step interval", "Time between dimming steps.");
        light["Min"] = new("Minimum brightness", "Lower dimming limit.", "%", Minimum: 0, Maximum: 50);
        light["Max"] = new("Maximum brightness", "Upper dimming limit.", "%", Minimum: 50, Maximum: 100);
        light["Wrap"] = Toggle("Continuous dimming", "Reverse at the brightness limits during a long press.");
        light["NoLast"] = Toggle("Start at maximum", "Use maximum brightness instead of the previous level.");
        light["RGBalt"] = Toggle("Alternate RGB controls", "Cycle primary colours with a pulse.");
        light["AlarmPeriod"] = new("Alarm flash interval", "Duration of a complete flash cycle.", "s", Minimum: .1m);
        light["AlarmClockPeriod"] = new("Wake fade time", "Fade time for the wake-up mood.", "min", Minimum: 0, Maximum: 60);
        light["MaxP"] = Seconds("Long press threshold", "Time until the controller recognizes a long press.");
        light["SceneMixTime"] = Seconds("Mood mixing time", "Time window for combining moods.");
        light["FadingTime"] = Seconds("Fade time", "Transition time when the lighting level changes.");
        light["DayMinTemp"] = new("Warm colour limit", "Lower daylight colour temperature.", "K", Minimum: 0);
        light["DayMaxTemp"] = new("Cool colour limit", "Upper daylight colour temperature.", "K", Minimum: 0);
        light["AlarmBrightness"] = Percent("Alarm brightness", "Lighting level used by the alarm.");

        var audio = Group("MusicPlayer");
        audio["DefVol"] = new("Default volume", "Startup volume. Keep −1 to use the previous level.", "%", Minimum: -1, Maximum: 100);
        audio["Step"] = Percent("Volume step", "Change applied by one volume command.");
        audio["MaxVol"] = Percent("Maximum volume", "Limit for normal playback.");
        audio["AlarmVol"] = Percent("Alarm volume", "Minimum playback level for alarms.");
        audio["BellVol"] = Percent("Doorbell volume", "Minimum playback level for the doorbell.");
        audio["BuzzVol"] = Percent("Buzzer volume", "Minimum playback level for the buzzer.");
        audio["TTSVol"] = Percent("Announcement volume", "Minimum playback level for text to speech.");
        audio["BuzzerFav"] = new("Buzzer favourite", "Favourite number used for the buzzer.", Minimum: 0);
        var central = Group("CentralMusic");
        central["DblClk"] = audio["DblClk"] = Seconds("Double click", "Maximum interval between two clicks.");
        central["IgnoreROff"] = audio["IgnoreROff"] = Toggle("Ignore room off", "Ignore the room-wide off command.");

        var presence = Group("PresenceDetector");
        presence["ParamTOn"] = Seconds("Presence hold", "Time to keep presence active after detection.");
        presence["ParamTWarn"] = Seconds("Warning time", "Warning interval before presence ends.");
        var alarm = Group("AlarmClock");
        alarm["AlarmTime"] = Seconds("Alarm duration", "Duration of the alarm signal.");
        alarm["PrepTime"] = Seconds("Preparation time", "Lead time before the alarm.");
        alarm["SnoozeTime"] = Seconds("Snooze time", "Delay before the alarm repeats.");
        alarm["BrightInact"] = Percent("Inactive brightness", "Display brightness while inactive.");
        alarm["BrightAct"] = Percent("Active brightness", "Display brightness when active.");
        alarm["ParWakeAlarmVolume"] = Percent("Wake volume", "Audio level for the wake-up alarm.");
        Group("PButtonT")["Time"] = Seconds("Pulse duration", "Length of the output pulse.");
        Group("Switch2Button")["Time"] = Seconds("Pulse duration", "Length of the output pulse.");
        Group("DayTimer")["PulseTime"] = Seconds("Pulse duration", "Length of timer pulses.");
        var pulse = Group("PulseGen");
        pulse["TimeHigh"] = Seconds("High time", "Duration of the on portion of each cycle.");
        pulse["TimeLow"] = Seconds("Low time", "Duration of the off portion of each cycle.");
        var garden = Group("Irrigation");
        for (int n = 1; n <= 8; n++) garden["Tv" + n] = Seconds($"Zone {n} duration", "Run time for this irrigation zone.");
        Group("Radio")["Max"] = NativeProperties.Max;
        result["Radio"]["Mode"] = NativeProperties.Mode;
        Group("PulseAt")["Time"] = NativeProperties.Pulse;
        return result;
    }
}
