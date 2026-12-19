using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed record PortHelp(string Title, string Detail, string Description, string Connections)
{
    internal static SignalKind? Kind(string type, string key, bool output)
    {
        if (!Primitive.Names.Contains(type)) return null;
        var block = Primitive.Get(type).Block;
        var port = (output ? block.Outputs : block.Inputs).FirstOrDefault(f => f.Name == key);
        return port?.Type switch
        {
            Scalar value => value.Kind,
            FixedArray { Element: Scalar item } => item.Kind,
            _ => null
        };
    }

    internal static string Describe(string type, string key, bool output) => (type, key) switch
    {
        ("AutoJalousie" or "CentralShade", _) => key switch
        {
            "InputTriggerUp" => "Raise the shade while the button is pressed.",
            "InputTriggerDown" => "Lower the shade while the button is pressed.",
            "EndUp" => "Open fully.",
            "EndDown" => "Close fully.",
            "Shade" => "Move to the configured shading position.",
            "AutoShade" => "Request automatic shading based on the sun’s position.",
            "ReactAutoShade" => "Restart automatic shading after a manual override.",
            "EnAutoShade" => "Enable automatic shading.",
            "Safety" => "Wind alarm. Move to the configured protection position.",
            "Window" => "Connect the door or window contact.",
            "Stop" => "Stop movement or lock the controller.",
            "InputTrigger" => "Use one button to open, stop and close.",
            "InputDisable" => "Disable operation from the local buttons.",
            "ManualPosition" => "Set the shade position in percent.",
            "ManualLamelle" => "Set the slat position in percent.",
            "Gesture" => "Receive commands from a multi-button control.",
            "OutputUp" => "Drive the motor in the opening direction.",
            "OutputDown" => "Drive the motor in the closing direction.",
            "OutputPos" => "Current shade position in percent.",
            "OutputLPos" => "Current slat position in percent.",
            "OutputAutoShade" => "Indicates whether automatic shading is active.",
            "OutputSafety" => "Indicates whether wind protection is active.",
            "OutputLock" => "Indicates whether the controller is locked.",
            "OutputCombined" => "Combined shading status.",
            "TargetPos" => "Requested shade position.",
            "OutOpen" => "Count of open shades in this group.",
            "OutClose" => "Count of closed shades in this group.",
            _ => ""
        },
        ("InputRef", _) => "Signal from the mapped input channel.",
        ("OutputRef" or "OutputRefLM", _) => "Send a signal to the mapped output channel.",
        ("And", _) => "Q is on when both inputs are on.",
        ("Or", _) => "Q is on when at least one input is on.",
        ("Not", _) => "Q is the inverse of I.",
        ("Branch", "Condition") => "Choose the True or False branch when Exec fires.",
        ("IfElse" or "NumberIfElse" or "ExecIfElse" or "IfNumberEquals", "Then") => "Use this signal when the compile-time condition is true.",
        ("IfElse" or "NumberIfElse" or "ExecIfElse" or "IfNumberEquals", "Else") => "Use this signal when the compile-time condition is false.",
        ("IfElse" or "NumberIfElse" or "ExecIfElse" or "IfNumberEquals", "Value") => "The selected signal is wired directly at compile time.",
        ("Branch", "True" or "False") => $"Run when the condition is {key.ToLowerInvariant()}.",
        ("Sequence", "First") => "Run immediately when the sequence starts.",
        ("Sequence", "Second") => "Run after the configured delay.",
        ("Delay", "Then") => "Continue after the configured delay.",
        ("Event", _) => "Start an execution pulse from a Boolean trigger.",
        ("Pulse", _) => "Produce a Boolean pulse from an execution signal.",
        (_, "Exec") => "Start this step when an execution pulse arrives.",
        ("Reroute" or "NumberReroute" or "ExecReroute", _) => "Pass the incoming signal through unchanged.",
        ("Constant" or "NumberConstant", _) => "Use the value set in Details.",
        ("ToNumber", _) => "Convert off to 0 and on to 1.",
        ("Variable", "Set") => "Store true until reset.",
        ("NumberVariable", "Write") => "Store the current input value.",
        ("Variable" or "ReadVariable" or "ReadNumber" or "NumberVariable", "Value") =>
            output ? "Read the stored variable." : "Value to store on Write.",
        ("Add", _) => "AQ = Input1 + Input2",
        ("Sub", _) => "AQ = Input1 − Input2",
        ("Mult", _) => "AQ = Input1 × Input2",
        ("Greater", _) => "Q is on when Input1 > Input2.",
        ("GreaterEqual", _) => "Q is on when Input1 ≥ Input2.",
        ("Less", _) => "Q is on when Input1 < Input2.",
        ("LessEqual", _) => "Q is on when Input1 ≤ Input2.",
        ("Equal", _) => "Q is on when both values match.",
        ("LongClick", "Q1") => "Short button press.",
        ("LongClick", "Q2" or "Q3" or "Q4") => $"Button hold in duration range {key[1]}.",
        ("Memory", _) => output ? "Read the stored signal." : "Signal to store.",
        ("Monoflop", "Q") => "Pulse for the configured duration.",
        ("Monoflop", "Time") => "Optional duration in seconds. A connected analog signal supplies the pulse length; otherwise the configured time is used.",
        ("OnPulseDelay", "Q") => "Pulse after the configured delay.",
        ("MultiClick", "Q1" or "Q2" or "Q3" or "Q4") => $"Detect a sequence of {key[1]} click{(key == "Q1" ? "" : "s")}.",
        ("LightController" or "LightController2", _) when key.StartsWith("AQ", StringComparison.Ordinal) =>
            "Control lighting circuit " + key[2..] + ".",
        (_, "InputS" or "InputTriggerOn") => "Switch the output on.",
        (_, "InputR" or "InputTriggerOff") => "Switch the output off.",
        (_, "InputTrigger") => "Connect the signal that triggers this block.",
        (_, "InputDisable") => "Disable the block’s control inputs.",
        (_, "InputReset" or "Reset") => "Reset the block.",
        (_, "Brightness") => "Measured brightness.",
        (_, "Move") => "Motion detection signal.",
        (_, "Temp") => "Measured room temperature.",
        (_, "TempO") => "Outdoor temperature.",
        (_, "Window") => "Door or window contact.",
        _ => ""
    };
}

internal sealed partial class BlueprintCanvas
{
    private readonly DispatcherTimer helpDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Pin? helpPin;
    private PortHelp? visibleHelp;

    private void TrackHelp(Pin? pin)
    {
        if (helpPin == pin) return;
        helpDelay.Stop();
        helpPin = pin;
        if (visibleHelp != null) { visibleHelp = null; InvalidateVisual(); }
        if (pin != null) helpDelay.Start();
    }

    internal void ShowHelp()
    {
        helpDelay.Stop();
        if (helpPin == null) return;
        visibleHelp = HelpFor(helpPin.Path);
        InvalidateVisual();
    }

    internal PortHelp HelpFor(string path)
    {
        var pin = pins[path];
        var card = cards.First(c => c.Pins.Contains(pin));
        var peers = (pageWires ?? functionWires).Where(w => (pin.Source ? w.From : w.To) == path)
            .Select(w => pin.Source ? w.To : w.From).Where(pins.ContainsKey).Distinct().ToArray();
        string Endpoint(string id) => cards.First(c => c.Pins.Contains(pins[id])).Name + " · " + pins[id].Label;
        string connections = peers.Length == 0 ? linked.Contains(path) ? "Connected outside this view" : "Unconnected" :
            (pin.Source ? "To   " : "From   ") + string.Join(", ", peers.Take(2).Select(Endpoint)) +
            (peers.Length > 2 ? $"  +{peers.Length - 2} more" : "");
        if (MappingExpansion.IsPort(path))
            return new(pin.Label, "Compile time · typed room mapping", "Expands the room's asset and action assignments into individual native connections." +
                (functionPins?.Direct is { } direct && (path == direct.Port || path == direct.DetailPort) ? " Right-click to show or hide the expanded route arrays." : ""), connections);
        if (DisplayedScene?.Ports[path] is { Publication: { } published } publication)
        {
            var native = DisplayedScene.Project.Index.Connectors[publication.Pins.Single()];
            var source = DisplayedScene.Project.Index.Objects[native.ObjectId];
            return new(published.Path, $"{(published.AvailableInBlueprint ? "Published output" : "Disabled publication") } · {published.Type}",
                $"{source.Title} · {source.Type}.{native.Key}\nRight-click to edit name, namespace or room. Drag to wire locally.",
                peers.Length == 0 ? published.AvailableInBlueprint ? "Available throughout the house" : "Enable publication to use in Blueprint logic" : connections);
        }
        if (DisplayedScene?.Ports[path] is { Members: { } members } bundled)
        {
            var tip = DisplayedScene.Blocks[bundled.Block].Call?.Definition.PortTooltips?.GetValueOrDefault(
                (bundled.Output ? "out." : "in.") + bundled.Name[2..]);
            var groupDetail = members.Length == 1 ? $"{bundled.ReferenceType} · Individual pins shows the raw signal" :
                $"{bundled.ReferenceType} · {members.Length} signals · switch to Individual pins to edit separately";
            return new(card.Name + " · " + pin.Label, groupDetail,
                (tip == null ? "" : tip + "\n") + string.Join("\n", members.Select(p => p.Name +
                    (p.HardwareName == null ? "" : " · " + p.HardwareName))), connections);
        }
        if (DisplayedScene == null && functionPins?.Groups.GetValueOrDefault(path) is { } group)
        {
            if (group.MappingArray)
                return new(group.Port.Label, $"Compile-time array · {group.Members.Length} available signals",
                    "Right-click to expand or recombine the slots. The active count is determined for each function instance.", connections);
            var definitionGraph = card.Id is "in" or "out" ? doc.Graph : doc.Graph.Nodes[card.Id].Call is { } nameOfCall
                ? doc.Program.Functions[nameOfCall] : null;
            var tip = definitionGraph?.PortTooltips?.GetValueOrDefault((group.Prefix.EndsWith("in.") ? "in." : "out.") + group.Port.Name);
            return new(group.Port.Label, group.Port.Type + " · " + string.Join(", ",
                definitionGraph == null ? group.Port.Fields : ReferencePort.Names(group.Port.Type)),
                (tip == null ? "" : tip + "\n") + "Right-click to split or recombine the raw pins.", connections);
        }
        if (DisplayedScene == null && path.StartsWith("in.", StringComparison.Ordinal) &&
            doc.Graph.PublishedInputs?.GetValueOrDefault(path[3..]) is string publicationId &&
            doc.Program.PublishedSignals?.GetValueOrDefault(publicationId) is { } reference)
            return new(pin.Label, "Published signal · " + reference.Type,
                reference.Path + "\n" + (doc.Graph.PortTooltips?.GetValueOrDefault(path) ?? reference.Description ?? "") +
                "\nCalls can override this default or supply an individual input.", connections);
        if (DisplayedScene?.Ports[path].HardwareName is string hardware)
            return new(card.Name + " · " + pin.Label, DisplayedScene.Blocks[card.Id].Asset switch
                {
                    { Kind: RoomAsset.Temperature } => "Temperature · Number",
                    { Kind: RoomAsset.Motion } => "Motion detected · Boolean",
                    { Kind: "Windows" } => "Window open · Boolean",
                    { Kind: RoomAsset.Published } => "Published signal · " + pin.Label,
                    _ when pin.Source => "Button contact",
                    var asset => asset?.DeviceType ?? "Shade motor"
                },
                hardware + (DisplayedScene.Blocks[card.Id].Asset?.Kind == RoomAsset.Published
                    ? "   ·   Manage in House → Published signals." : "   ·   Edit the mapping in Room layout."), connections);
        if (RoomAsset.IsWindow(path))
            return new(RoomAsset.WindowName, "Compile time · window or shading group",
                "Supplies the mapped blind and its settings from Room layout. Use the separate Window signal for a physical contact.", connections);
        string type = card.Type, name = pin.Label;
        bool output = pin.Source;
        Subgraph? definition = null;
        string? value = null;
        bool unresolved = false;
        SignalKind? kind;
        if (DisplayedScene is { } scene)
        {
            var port = scene.Ports[path];
            if (scene.Blocks[port.Block].Call is { } call && port.Address.StartsWith(call.Id + ".", StringComparison.Ordinal))
            {
                type = call.Name;
                definition = call.Definition;
                if (output && call.Graph.WindowOutputs.TryGetValue(port.Address[(call.Id.Length + 5)..], out var label) && label == name)
                    name = port.Address[(call.Id.Length + 5)..].Split('[')[0];
                unresolved = port.Pins.Length == 0 && !(output
                    ? call.Forwarded.ContainsKey(name) : call.Forwarded.ContainsValue(name));
            }
            else if (scene.Project.Index.Connectors.TryGetValue(port.Address, out var native))
            {
                type = scene.Project.Index.Objects[native.ObjectId].Type;
                name = native.Key;
                if (!output) value = native.DefaultValue;
            }
            kind = definition == null ? PortHelp.Kind(type, name, output) :
                (output ? definition.Outputs : definition.Inputs).GetValueOrDefault(name);
        }
        else
        {
            kind = FunctionExtraction.Kind(doc.Program, doc.Graph, path);
            name = path[(path.LastIndexOf('.') + 1)..];
            if (card.Id is "in" or "out" or "$published")
            {
                output = card.Id == "out";
                type = doc.Active;
                definition = doc.Graph;
            }
            else if (doc.Graph.Nodes[card.Id].Call is { } call)
                definition = doc.Program.Functions[call];
        }
        string role = output ? "Output" : "Input";
        string key = (output ? "out." : "in.") + name;
        string title = (definition == null ? BlockNames.Display(type) : type) + "  ·  " + PortGroups.Display(name);
        string detail = kind == null ? role : $"{role}  ·  {kind}";
        if (!string.IsNullOrWhiteSpace(value)) detail += "  ·  Default " + value;
        string description = definition == null ? PortHelp.Describe(type, name.Split('[')[0], output) :
            definition.PortTooltips?.GetValueOrDefault(key) ?? "";
        if (definition != null && description.Length == 0)
        {
            var links = definition.Wires.Where(w => (output ? w.To : w.From) == key)
                .Select(w => output ? w.From : w.To).Take(3).ToArray();
            if (links.Length > 0) description = (output ? "Reads " : "Feeds ") + string.Join(", ", links);
            else unresolved = true;
        }
        if (unresolved) description = (description + "\nNo internal wire in " + type + ".").Trim();
        return new(title, detail, description, connections);
    }

    private void DrawHelp(DrawingContext dc)
    {
        if (visibleHelp is not { } help || helpPin == null || ActualWidth < 160 || ActualHeight < 100) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var rows = new List<FormattedText>();
        void Row(string text, string color, int size, int lines)
        {
            if (text.Length == 0) return;
            rows.Add(new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                size == 15 ? bold : regular, size, Ink(color), dpi)
            {
                MaxTextWidth = Math.Min(330, ActualWidth - 44), MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis
            });
        }
        Row(help.Title, "F2F6FC", 15, 2);
        Row(help.Detail, "78E3CA", 12, 2);
        Row(help.Description, "E1E9F5", 13, 6);
        Row(help.Connections, "A8BCD5", 12, 2);
        double width = rows.Max(t => t.Width) + 26, height = rows.Sum(t => t.Height + 4) + 16;
        var at = new Point(helpPin.At.X * scale + offset.X, helpPin.At.Y * scale + offset.Y);
        double x = Math.Clamp(at.X - width / 2, 8, Math.Max(8, ActualWidth - width - 8));
        double y = at.Y + height + 32 <= ActualHeight ? at.Y + 23 : Math.Max(8, at.Y - height - 23);
        var box = new Rect(x, y, width, height);
        dc.DrawRoundedRectangle(Ink("FC19222E"), new(Ink("546982"), 1), box, 7, 7);
        y += 10;
        foreach (var row in rows)
        {
            dc.DrawText(row, new(x + 13, y));
            y += row.Height + 4;
        }
    }
}
