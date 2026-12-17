using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record NativeProfile(string Type, int Count, string Mode, string[] Inputs, string[] Outputs,
    string[] OtherConnectors);

public static class BlockLibrary
{
    public static NativeProfile[] Inspect(NativeProject? source)
    {
        var index = source?.Index;
        var objects = index?.Objects.Values.Where(o => o.PageId != null && o.ParentId == o.PageId).ToLookup(o => o.Type);
        var ports = index?.Connectors.Values.ToLookup(c => c.ObjectId);
        var incoming = index?.Connections.Select(c => c.Target.Id).ToHashSet();
        var outgoing = index?.Connections.Select(c => c.Source.Id).ToHashSet();
        return Primitive.Names.Union(objects?.Select(g => g.Key) ?? []).Order().Select(name =>
        {
            var spec = Primitive.Names.Contains(name) ? Primitive.Get(name) : null;
            var group = objects?[name].ToArray() ?? [];
            var pins = group.SelectMany(o => ports![o.Id]).ToArray();
            string[] Fields(IEnumerable<Field>? known, HashSet<string>? connected) =>
                (known?.Select(p => p.Name) ?? []).Union(pins.Where(c => connected!.Contains(c.Id)).Select(p => p.Key))
                    .Order().ToArray();
            var inputs = Fields(spec?.Block.Inputs, incoming);
            var outputs = Fields(spec?.Block.Outputs, outgoing);
            var other = pins.Select(p => p.Key).Union(spec?.Keys ?? []).Union(spec?.Parameters.Keys.AsEnumerable() ?? []).Except(inputs).Except(outputs).Order().ToArray();
            string mode = spec == null ? "Inventory" : Primitive.IsStudio(name) ? "Studio" :
                spec.Imported ? "Existing" : "Create";
            return new NativeProfile(name, group.Length, mode, inputs, outputs, other);
        }).ToArray();
    }
}

internal sealed partial record Primitive
{
    private static IEnumerable<Primitive> Extended()
    {
        // Connect only explicitly wired ports of existing controllers. Config
        // retains schedules, safety inputs, calibration and unmodelled outputs.
        static Primitive Existing(string type, string inputs, string outputs)
        {
            static Field[] Pins(string fields) => fields.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.StartsWith('#') ? new Field(s[1..], new Scalar(SignalKind.Number)) : Port(s)).ToArray();
            var block = new NativeBlock(type, Pins(inputs), Pins(outputs));
            return new(block, [], block.Inputs.Concat(block.Outputs).Select(f => f.Name).ToArray(), [],
                Imported: true, PreserveUnused: true);
        }
        yield return Existing("IRoomcontrol", "#Temp Window Comfort Save Move Stop", "#AQ Q Qs");
        yield return Existing("HeatIRoomController2", "#Temp Window Comfort Save Move #TempO #InCo2 #InHumid", "#AQh #AQc Qs");
        yield return Existing("HVACController", "#Temp Boost Stop HeatAvailable CoolAvailable ManualHeat",
            "OutHeat1 OutHeat2 OutCool1 OutCool2 OutFan OutFilter #OutAverageTemp OutError");
        yield return Existing("MeterDig", "A R #Ppwr", "#OPf #OMr #ORd #ORm #ORy");
        yield return Existing("MeterAbsUni", "#Pf #Mr R", "#OPf #OMr #ORd #ORm #ORlm #ORy");
        yield return Existing("EnergyManager2", "#Gpwr #Ppwr #Spwr #Soc Recalc", "OL1 OL2 OL3 OL4");
        yield return Existing("Fronius", "#InEnergyGenerated #InPowerGenerated #InEnergyConsumed #InPowerConsumed #InEnergyDelivered",
            "#GridPower #PowerProduced #PowerConsumed #StoragePower #StorageState #TotalEnergyDelivered #MonEnergyConsumed");
        yield return Existing("PushButton", "InputTrigger On Reset InputDisable", "Q Qon Qoff");
        yield return Existing("PButtonT", "InputTrigger Reset InputDisable", "Q");
        yield return Existing("DayTimer", "InputTrigger Reset", "#AQ Qon Qoff");
        yield return Existing("PresenceDetector", "InputActivate InputExtend InputTrigger InputReset", "OutputPresence OutputActive OutputOn OutputOff");
        yield return Existing("LightController", "I1 I2 I3 I4 I5 I6 I7 I8 On Reset Move #Brightness",
            "#AQ1 #AQ2 #AQ3 #AQ4 #AQ5 #AQ6 #AQ7 #AQ8");
        yield return Existing("Avg", "#Input Reset", "#AQ");
        yield return Existing("AMinmax", "#Input #Min #Max", "#AQ");
        yield return Existing("AnalogMultiplexer2", "Select #Input1 #Input2 InputDisable", "#AQ");

        foreach (var (type, kind) in new[] { ("Reroute", SignalKind.Boolean), ("NumberReroute", SignalKind.Number),
                     ("ExecReroute", SignalKind.Execution) })
        {
            var value = new Field("Value", new Scalar(kind));
            yield return new(new(type, [value], [value]), ["Value"], [], []);
        }
        yield return new(new("Constant", [], [Port("Value")]), [], [],
            new() { ["Value"] = new(SignalKind.Boolean, System.Text.Json.JsonSerializer.SerializeToElement(false)) });
        yield return new(new("NumberConstant", [], [new Field("Value", new Scalar(SignalKind.Number))]), [], [],
            new() { ["Value"] = new(SignalKind.Number, System.Text.Json.JsonSerializer.SerializeToElement(0)) });
    }
}
