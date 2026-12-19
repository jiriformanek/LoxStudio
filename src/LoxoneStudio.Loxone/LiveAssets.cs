using System.Globalization;

namespace LoxoneStudio.Loxone;

internal readonly record struct LiveSignal(Guid Id, bool Invert = false)
{
    internal LiveValue? Read(IReadOnlyDictionary<Guid, LiveValue> readings) => readings.TryGetValue(Id, out var value)
        ? Invert && value.Number.HasValue ? new LiveValue(value.Active ? 0 : 1) : value : null;
}

// Match by native identity and documented state keys. In particular, a light
// circuit and the whole lighting controller have different live states.
internal sealed class LiveSignalResolver
{
    internal NativeProject Project { get; }
    private readonly Dictionary<Guid, LiveState> states;
    private readonly ILookup<Guid?, LiveState> owners;
    private readonly ILookup<string, LiveState> actions;
    private readonly Dictionary<string, HardwareChannel> channels;

    internal LiveSignalResolver(NativeProject project, IEnumerable<LiveState> catalog)
    {
        Project = project;
        states = catalog.ToDictionary(s => s.Id);
        owners = states.Values.ToLookup(s => s.Control);
        actions = states.Values.Where(s => s.Action != null).ToLookup(s => Normalize(s.Action!), StringComparer.OrdinalIgnoreCase);
        channels = project.Hardware.Channels.ToDictionary(c => c.Id);
    }

    private static string Normalize(string action)
    {
        var split = action.Split('/', 2);
        return LiveStates.TryId(split[0], out var id) ? id.ToString("D") + (split.Length > 1 ? "/" + split[1] : "") : action;
    }

    internal LiveSignal? Exact(string? id) => LiveStates.TryId(id, out var guid) && states.ContainsKey(guid) ? new(guid) : null;

    internal LiveState[] Controls(string? id) => LiveStates.TryId(id, out var guid) ? owners[guid].ToArray() : [];

    internal LiveSignal? State(string? owner, params string[] keys) => Pick(Controls(owner), keys);

    private static LiveSignal? Pick(IEnumerable<LiveState> controls, string[] keys)
    {
        foreach (var key in keys)
        {
            var matches = controls.Where(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 1) return new(matches[0].Id);
        }
        return null;
    }

    private LiveSignal? Scalar(string? owner, bool numeric)
    {
        var candidates = Controls(owner).Where(s => s.Type is null or "InfoOnlyDigital" or "InfoOnlyAnalog" or "InfoOnlyText" or
            "Switch" or "Pushbutton" or "Dimmer" or "Slider" or "PresenceDetector").ToArray();
        return Pick(candidates, numeric ? ["value", "position", "active"] : ["active", "value"]);
    }

    private LiveSignal? Raw(string? owner) => owner != null && channels.ContainsKey(owner) &&
        LiveStates.TryId(owner, out var id) && !states.ContainsKey(id) ? new(id) : null;

    internal LiveSignal? Connector(string? id, bool input = false) => Resolve(id, input, []);

    private LiveSignal? Resolve(string? id, bool input, HashSet<string> visited)
    {
        if (id == null || !visited.Add(id)) return null;
        if (Exact(id) is { } exact) return exact;
        if (!Project.Index.Connectors.TryGetValue(id, out var pin)) return null;
        var obj = Project.Index.Objects[pin.ObjectId];
        var hw = Project.Hardware;
        LiveSignal? Driver(string target)
        {
            var drivers = hw.Drivers(target).Take(2).ToArray();
            return drivers.Length == 1 ? Resolve(drivers[0].Source.Id, false, visited) : null;
        }
        LiveSignal? HardwareConsumer()
        {
            var targets = hw.Consumers(id).Where(c => hw.Drivers(c.Target.Id).Count() == 1)
                .Select(c => Project.Index.Objects[c.Target.ObjectId])
                .Where(o => o.Type == "OutputRef").Select(o => Raw(o.ReferenceId)).OfType<LiveSignal>().Distinct().Take(2).ToArray();
            return targets.Length == 1 ? targets[0] : null;
        }
        if (input)
        {
            if (Driver(id) is { } driver) return driver;
            if (obj.Type is "IRoomcontrol" or "HeatIRoomController2" && pin.Key == "Temp") return State(obj.Id, "tempActual");
            return null;
        }
        if (obj.Type == "InputRef" && pin.Key is "Q" or "AQ")
        {
            var source = hw.Port(obj.Id, pin.Key == "Q" ? "I" : "AI");
            if (source != null && hw.Drivers(source.Id).Any()) return Driver(source.Id);
            return Scalar(obj.ReferenceId, pin.Key == "AQ") ?? Scalar(obj.Id, pin.Key == "AQ");
        }
        if (obj.Type == "AutoJalousie")
            return (pin.Key switch
            {
                "OutputUp" => State(obj.Id, "up"), "OutputDown" => State(obj.Id, "down"),
                "OutputPos" => State(obj.Id, "position"), _ => null
            }) ?? HardwareConsumer();
        if (obj.Type == "LightController2" && pin.Key.StartsWith("AQ", StringComparison.Ordinal) &&
            int.TryParse(pin.Key[2..], out int circuit) && circuit is >= 1 and <= 20)
            return Scalar(pin.Id, true) ?? Pick(actions[Normalize(obj.Id + "/AI" + circuit)], ["active", "position", "value", "color"]) ?? HardwareConsumer();
        if (channels.TryGetValue(obj.Id, out var channel) && channel.Input &&
            (channel.First == pin.Id || channel.First == null && pin.Key is "Q" or "AQ"))
            return Scalar(obj.Id, channel.Analog) ?? Raw(obj.Id);
        if (obj.Type is "PushButton" or "OutputRef" or "OutputRefLM")
            return Scalar(obj.ReferenceId ?? obj.Id, pin.Key == "AQ") ?? Scalar(obj.Id, pin.Key == "AQ");
        return HardwareConsumer();
    }

    internal LiveSignal? Contact(SubgraphProgram program, string? reference, bool numeric = false, bool invert = false)
    {
        LiveSignal? value = null;
        if (PublishedSignal.Pin(reference) is string publication)
        {
            if (program.PublishedSignals?.GetValueOrDefault(publication) is { } signal)
                value = Connector(signal.ConnectorId(publication));
        }
        else if (reference != null && Project.Index.Objects.GetValueOrDefault(reference) is { } obj)
        {
            if (obj.Type == "InputRef")
            {
                var candidates = new[] { Project.Hardware.Port(obj.Id, "Q"), Project.Hardware.Port(obj.Id, "AQ") }.OfType<Connector>().ToArray();
                var used = candidates.Where(p => Project.Hardware.Consumers(p.Id).Any()).ToArray();
                var pin = numeric ? candidates.FirstOrDefault(p => p.Key == "AQ") : used.Length == 1 ? used[0] :
                    candidates.FirstOrDefault(p => p.Key == "Q" && Project.Hardware.Port(obj.Id, "I") is { } input &&
                        Project.Hardware.Drivers(input.Id).Any()) ?? candidates.FirstOrDefault(p => p.Key == "AQ") ?? candidates.FirstOrDefault();
                value = Connector(pin?.Id);
                // A temperature used by the room controller has the same
                // measured value in that controller's published tempActual.
                if (numeric && (value == null || !states.ContainsKey(value.Value.Id)) && pin != null)
                {
                    var temperatures = Project.Hardware.Consumers(pin.Id).Where(c => c.Target.Key == "Temp" &&
                        Project.Index.Objects[c.Target.ObjectId].Type is "IRoomcontrol" or "HeatIRoomController2")
                        .Select(c => State(c.Target.ObjectId, "tempActual")).OfType<LiveSignal>().Distinct().ToArray();
                    if (temperatures.Length == 1) value = temperatures[0];
                }
            }
            else value = Scalar(reference, numeric) ?? Raw(reference);
        }
        return value is { } found ? found with { Invert = found.Invert ^ invert } : null;
    }

    internal LiveSignal? Output(string? reference)
    {
        if (reference == null || !Project.Index.Objects.TryGetValue(reference, out var obj)) return null;
        var pins = new[] { Project.Hardware.Port(obj.Id, "AI"), Project.Hardware.Port(obj.Id, "I") }.OfType<Connector>().ToArray();
        var driven = pins.Where(p => Project.Hardware.Drivers(p.Id).Any()).ToArray();
        if (driven.Length == 1 && Connector(driven[0].Id, true) is { } signal) return signal;
        return Scalar(obj.ReferenceId ?? obj.Id, driven.FirstOrDefault()?.Key == "AI") ?? Raw(obj.ReferenceId ?? obj.Id);
    }
}

internal sealed record RoomLiveValue(string Summary, bool? Active = null, bool?[]? Contacts = null,
    bool? WindowOpen = null, double? ShadePosition = null);

internal sealed class RoomLiveBinding(string kind, Dictionary<string, LiveSignal> signals, int contacts = 0,
    RoomLiveBinding[]? members = null, bool hasShade = false)
{
    internal IEnumerable<Guid> StateIds => signals.Values.Select(s => s.Id)
        .Concat(members?.SelectMany(m => m.StateIds) ?? []);
    internal IReadOnlyDictionary<string, LiveSignal> Signals => signals;

    internal static RoomLiveBinding? Asset(SubgraphProgram program, RoomAsset asset, LiveSignalResolver resolver)
    {
        if (asset.Kind == RoomAsset.Published)
        {
            var signal = program.PublishedSignals?.GetValueOrDefault(asset.Item);
            var source = signal == null ? null : resolver.Connector(signal.ConnectorId(asset.Item));
            return new(asset.Kind, source is { } value ? new() { ["value"] = value } : []);
        }
        if (asset.FindRoom(program) is not { } room) return null;
        if (asset.Kind == RoomAsset.Group)
        {
            var group = room.ShadingGroups?.FirstOrDefault(g => g.Id == asset.Item);
            if (group == null) return null;
            return new(asset.Kind, [], members: (room.Items ?? []).Where(i => group.WindowIds.Contains(i.Id))
                .Select(i => Item(program, room, i, resolver)).ToArray());
        }
        if (asset.Kind == RoomAsset.Mapping)
        {
            var mapping = room.Mappings?.FirstOrDefault(m => m.Id == asset.Item);
            if (mapping == null) return null;
            var ids = mapping.Rows.Select(r => r.Source.Item).Concat(mapping.Targets.SelectMany(t =>
                t.Endpoint.Kind == RoomMapping.LightGroupKind ? room.LightGroups?.FirstOrDefault(g => g.Id == t.Endpoint.Item)?.LightIds ?? [] :
                [t.Endpoint.Item])).ToHashSet();
            return new(asset.Kind, [], members: (room.Items ?? []).Where(i => ids.Contains(i.Id)).Select(i => Item(program, room, i, resolver)).ToArray());
        }
        return asset.FindItem(program) is { } item ? Item(program, room, item, resolver, asset.Kind) : null;
    }

    internal RoomLiveValue Read(IReadOnlyDictionary<Guid, LiveValue> values)
    {
        LiveValue? At(string key) => signals.TryGetValue(key, out var signal) ? signal.Read(values) : null;
        double? Number(string key) => At(key)?.Number;
        bool? On(string key) => Number(key) is double value ? value != 0 : null;
        string Text(string key) => At(key)?.Display ?? "—";
        static string Flag(bool? value, string on, string off) => value switch { true => on, false => off, _ => "—" };
        if (members != null)
        {
            var items = members.Select(m => m.Read(values)).ToArray();
            var known = items.Count(i => i.Active.HasValue);
            return new(known == 0 ? "— · no live values" : $"{items.Count(i => i.Active == true)} active · {known}/{items.Length} reporting",
                known == 0 ? null : items.Any(i => i.Active == true));
        }
        if (kind == "Buttons")
        {
            var pressed = Enumerable.Range(1, contacts).Select(n => On("contact" + n)).ToArray();
            return new(contacts == 1 ? Flag(pressed[0], "Pressed", "Released") :
                string.Join("  ", pressed.Select((p, i) => $"{i + 1} {Flag(p, "●", "○")}")),
                pressed.All(p => p == null) ? null : pressed.Any(p => p == true), pressed);
        }
        if (kind is "Windows" or RoomAsset.Shade)
        {
            var position = Number("position");
            var open = On("open");
            if (kind == "Windows" && !hasShade)
                return new(open == null ? "Window —" : Flag(open, "Window open", "Window closed"), open, WindowOpen: open);
            string shade = position is >= 0 and <= 1 ? $"Shade {position.Value:P0}" : "Shade —";
            if (On("up") == true && On("down") == true) shade += " · Motor conflict";
            else if (On("up") == true) shade += " · Moving up";
            else if (On("down") == true) shade += " · Moving down";
            var text = shade + (kind == "Windows" ? " · " + (open == null ? "Window —" : Flag(open, "Window open", "Window closed")) : "");
            return new(text, On("up") == true || On("down") == true || open == true ? true :
                position.HasValue || open.HasValue || On("up").HasValue || On("down").HasValue ? false : null,
                WindowOpen: open, ShadePosition: position is >= 0 and <= 1 ? position : null);
        }
        if (kind == RoomAsset.Temperature)
            return new(Number("value") is double temp ? temp.ToString("0.0", CultureInfo.CurrentCulture) + " °" : Text("value"));
        if (kind == RoomAsset.Motion) return new(Flag(On("value"), "Motion", "Clear"), On("value"));
        if (kind == "Audio")
        {
            var playing = Number("playing");
            string status = playing switch { 2 => "Playing", 1 => "Paused", 0 => "Stopped", _ => "—" };
            if (Number("volume") is double volume) status += $" · Vol {volume:0}%";
            return new(status, playing is >= 0 ? playing == 2 : null);
        }
        if (kind is "Heat" or "Lights")
            return new(Flag(On("value"), kind == "Heat" ? "Heating" : "On", "Off"), On("value"));
        return new(Text("value"), On("value"));
    }

    internal static RoomLiveBinding Item(SubgraphProgram program, StudioPage room, RoomItem item, LiveSignalResolver resolver,
        string? kind = null)
    {
        kind ??= item.Kind;
        var signals = new Dictionary<string, LiveSignal>();
        void Set(string key, LiveSignal? value) { if (value is { } signal) signals[key] = signal; }
        int contacts = 0;
        bool hasShade = false;
        if (item.Kind == "Buttons")
        {
            contacts = RoomAsset.Contacts(item).Length;
            for (int n = 1; n <= contacts; n++) Set("contact" + n, resolver.Contact(program, RoomAsset.Contact(item, n)));
        }
        else if (item.Kind is RoomAsset.Temperature or RoomAsset.Motion)
            Set("value", resolver.Contact(program, item.Reference, item.Kind == RoomAsset.Temperature, item.InvertContact == true && item.Kind == RoomAsset.Motion));
        else if (item.Kind == "Windows")
        {
            Set("open", resolver.Contact(program, item.OpenReference, invert: item.InvertContact == true));
            var controllers = WindowExpansion.Targets(program, room, item);
            hasShade = controllers.Length > 0 || item.Reference != null || item.DownReference != null;
            if (controllers.Length == 1)
            {
                string controller = controllers[0];
                Set("position", resolver.State(controller, "position") ?? resolver.Connector(resolver.Project.Hardware.Port(controller, "OutputPos")?.Id));
                Set("up", resolver.State(controller, "up") ?? resolver.Connector(resolver.Project.Hardware.Port(controller, "OutputUp")?.Id));
                Set("down", resolver.State(controller, "down") ?? resolver.Connector(resolver.Project.Hardware.Port(controller, "OutputDown")?.Id));
            }
            var asset = new RoomAsset(room.Id, item.Id, RoomAsset.Shade);
            if (!signals.ContainsKey("up")) Set("up", resolver.Output(item.Reference ?? asset.MotorReference(program, resolver.Project.Index, false)));
            if (!signals.ContainsKey("down")) Set("down", resolver.Output(item.DownReference ?? asset.MotorReference(program, resolver.Project.Index, true)));
        }
        else if (item.Kind == "Audio")
        {
            string? controller = item.Block;
            if (controller == null && item.Reference != null)
            {
                var drivers = resolver.Project.Index.Connections.Where(c => c.Target.ObjectId == item.Reference &&
                    resolver.Project.Index.Objects[c.Source.ObjectId].Type == "MusicPlayer").Select(c => c.Source.ObjectId).Distinct().ToArray();
                if (drivers.Length == 1) controller = drivers[0];
            }
            Set("playing", resolver.State(controller, "playState"));
            Set("volume", resolver.State(controller, "volume"));
        }
        else Set("value", resolver.Output(LightTarget.Reference(item, resolver.Project.Index)));
        return new(kind, signals, contacts, hasShade: hasShade);
    }
}
