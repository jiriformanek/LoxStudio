using System.Text.Json;
using System.Text.Json.Serialization;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// Presentation only. The compiler always sees the original wire.
public sealed record WireConnector(string From, string To, int Number)
{
    // Center relative to the associated pin, so the tag follows its block.
    public NodePosition? FromOffset { get; init; }
    public NodePosition? ToOffset { get; init; }
}

public sealed record RoomItem(string Kind, string Name, string? Block = null)
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    // Positions are fractions of the room outline. Only explicit Blueprint
    // connections consume the button or sensor's local input references.
    public NodePosition? Symbol { get; init; }
    public string? Reference { get; init; }
    public string? DownReference { get; init; }
    public string? OpenReference { get; init; }
    // Native app control associated with a room symbol for presentation.
    public string? AppStatusReference { get; init; }
    public bool? InvertContact { get; init; }
    // Contact 1 uses Reference so existing single buttons need no migration.
    public int? ContactCount { get; init; }
    public bool? SideBySide { get; init; }
    public Dictionary<int, string>? OtherContacts { get; init; }
    public bool? FollowWall { get; init; }
    public Dictionary<string, decimal>? ShadeSettings { get; init; }
}
public sealed record RoomOutline(double Left, double Top, double Width, double Height);
public sealed record LightGroup(string Id, string Name, string[] LightIds);
public sealed record HouseAccessory(string Name, string[] Pages);
public sealed record ShadingGroup(string Id, string Name, string[] WindowIds);

public sealed record StudioPage(string Id, string Name, Dictionary<string, string> Sections)
{
    public RoomItem[]? Items { get; init; }
    public RoomOutline? Outline { get; init; }
    // Geographic bearing of the top of the schematic, clockwise from north.
    // Missing means the original north-up orientation.
    public decimal? PlanBearing { get; init; }
    public LightGroup[]? LightGroups { get; init; }
    public RoomMapping[]? Mappings { get; init; }
    public ShadingGroup[]? ShadingGroups { get; init; }
    public string[]? LinkedRooms { get; init; }
    public bool? ShowInGarden { get; init; }
    // Section names above belong to the Config mapping. Room frames are a
    // Studio view and can group blocks from different mapped pages.
    public Dictionary<string, string>? BlockSections { get; init; }
    public Dictionary<string, NodePosition>? RoomLayout { get; init; }
    public bool? GroupByPurpose { get; init; }
    [JsonIgnore] public bool UsesRoomSections => GroupByPurpose ?? Id.StartsWith("room/", StringComparison.Ordinal);
}

public sealed record SubgraphProgram(Dictionary<string, Subgraph> Functions, IReadOnlyList<PageCall> Instances)
{
    public SecurityPlan? Security { get; init; }
    public Dictionary<string, Dictionary<string, string>>? Types { get; init; }
    public Dictionary<string, MappingType>? MappingTypes { get; init; }
    public Dictionary<string, TestScenario>? Scenarios { get; init; }
    public StudioPage[]? StudioPages { get; init; }
    // Stable room section IDs keep assignments intact when their labels change.
    public Dictionary<string, string>? RoomCategories { get; init; }
    public string[]? FunctionCategories { get; init; }
    // Keyed by hardware or memory ID, shared across all local reference symbols.
    public Dictionary<string, string>? HouseIo { get; init; }
    // Stable publication IDs, independent of display names and source changes.
    public Dictionary<string, PublishedSignal>? PublishedSignals { get; init; }
    // Outside page XML, so one device has one presentation across every room.
    public Dictionary<string, Dictionary<string, string>>? DevicePresentation { get; init; }
    public WireConnector[]? PageConnectors { get; init; }
    public Dictionary<string, PageDesign>? Pages { get; init; }
    public Dictionary<string, WindowRow[]>? WindowTables { get; init; }
    public HouseAccessory[]? Accessories { get; init; }
    public bool? Optimize { get; init; }
    public static SubgraphProgram Load(string path) => Parse(File.ReadAllBytes(path));
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(PortGroups.Definitions(this), Options);

    internal bool Repeats(string name)
    {
        var seen = new HashSet<string>();
        var pending = new Stack<string>();
        pending.Push(name);
        while (pending.TryPop(out var next))
        {
            if (!seen.Add(next) || !Functions.TryGetValue(next, out var graph)) continue;
            foreach (var node in graph.Nodes.Values)
            {
                if (node.Adopt?.Repeat == true) return true;
                if (node.Call != null) pending.Push(node.Call);
            }
        }
        return false;
    }

    public static SubgraphProgram Parse(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[3..];
        var reader = new Utf8JsonReader(json);
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Null)
                throw new InvalidDataException("Omit optional fields instead of using null.");

        var program = JsonSerializer.Deserialize<SubgraphProgram>(json, Options)
            ?? throw new InvalidDataException("Missing subgraph program.");
        return PortGroups.Expand(program);
    }

    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
}

public sealed record Subgraph(Dictionary<string, SignalKind> Inputs, Dictionary<string, SignalKind> Outputs,
    Dictionary<string, Node> Nodes, IReadOnlyList<Wire> Wires)
{
    public string? Category { get; init; }
    public Dictionary<string, string>? PortTooltips { get; init; }
    // A public input can default to a stable publication. An explicit caller
    // wire or binding supplies the input instead.
    public Dictionary<string, string>? PublishedInputs { get; init; }
    public WireConnector[]? Connectors { get; init; }
    public Dictionary<string, Parameter> Parameters { get; init; } = [];
    public Dictionary<string, NodePosition>? Layout { get; init; }
    public Dictionary<string, string>? InputGroups { get; init; }
    public Dictionary<string, string>? OutputGroups { get; init; }
    // Stable scalar keys for groups assembled from existing connected signals.
    public Dictionary<string, string[]>? GroupFields { get; init; }
    public MappingInputDefinition? MappingInput { get; init; }
    // Hide and remove interface leaves below the selected numeric count.
    public Dictionary<string, PortMinimum>? PortMinimums { get; init; }
    public HashSet<string>? SplitPins { get; init; }
    public Dictionary<string, string[]>? Comments { get; init; }
    public Dictionary<string, NodePosition>? Bookmarks { get; init; }
}

public sealed record NodePosition(double X, double Y);
public sealed record PortMinimum(string Parameter, int Minimum);
public sealed record Parameter(SignalKind Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Default = default)
{
    // Propagate an omitted argument instead of writing a guessed value into Config.
    public bool? Inherit { get; init; }
    public string? Caption { get; init; }
    public string? Help { get; init; }
    // Display unit for custom numeric parameters (for example °C).
    public string? Unit { get; init; }
    // Keep units, options and validation when a native setting is exposed and renamed.
    public string? NativeSetting { get; init; }
    // Discrete numeric parameters use explicit codes and display labels.
    public Dictionary<int, string>? Options { get; init; }
    // A Boolean compile-time parameter can default to whether a call input is connected.
    public string? ConnectedInput { get; init; }
    [JsonIgnore] public bool Required => Inherit != true && Default.ValueKind == JsonValueKind.Undefined;
}
public sealed record Selection(bool? Remanent = null, string? Title = null, string? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Wired = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Repeat = false);
public sealed record CompileWhen(string Parameter, bool Value);
public sealed record Node(string? Native = null, string? Call = null, string? Label = null, Selection? Adopt = null)
{
    // Missing retains the configuration access of older workspaces. New editor
    // nodes opt in explicitly; a call can forward its child's exported settings.
    public bool? ExposeConfiguration { get; init; }
    public string? ConfigurationLabel { get; init; }
    internal bool ConfigurationEnabled => ExposeConfiguration != false &&
        (Call != null || Native != null && !Primitive.IsStudio(Native));
    // An empty value requests an ordinary input on this particular call.
    public Dictionary<string, string>? PublishedOverrides { get; init; }
    // Older shading wrappers already forwarded window settings implicitly.
    public bool? WindowInput { get; init; }
    public CompileWhen? When { get; init; }
    public MappingExpansion? Expansion { get; init; }
    // An extracted call keeps the native identities its contents had in the caller.
    public bool? PreservePaths { get; init; }
    public string? Variable { get; init; }
    public Scope? Scope { get; init; }
    public Dictionary<string, JsonElement> Args { get; init; } = [];
}

// Id identifies a reference on a page. DeviceId explicitly selects its hardware endpoint.
public sealed record Binding(string Type, string Pin, string? Id = null, string? DeviceId = null);
public sealed record InstanceAnchor(string Id, string Name);
public sealed record PageCall(string Page, string Function, Dictionary<string, Binding> Inputs,
    Dictionary<string, Binding> Outputs)
{
    public Dictionary<string, string>? PublishedOverrides { get; init; }
    [JsonIgnore] internal HashSet<string>? WiredInputs { get; init; }
    public Dictionary<string, JsonElement> Args { get; init; } = [];
    public InstanceAnchor? Anchor { get; init; }
    public bool? KeepTitles { get; init; }
    [JsonIgnore] public string DisplayName => Anchor == null ? Page : $"{Page} · {Anchor.Name}";

    internal static void ValidatePages(IEnumerable<PageCall> calls)
    {
        foreach (var group in calls.GroupBy(c => c.Page))
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool repeatedPage = group.Count() > 1;
            foreach (var call in group)
            {
                if (string.IsNullOrWhiteSpace(call.Page) || repeatedPage && call.Anchor == null)
                    throw new InvalidDataException($"Invalid or duplicate page '{call.Page}'. Repeated calls need distinct native anchors.");
                if (call.Anchor is { } anchor && (string.IsNullOrWhiteSpace(anchor.Id) ||
                    string.IsNullOrWhiteSpace(anchor.Name) || !ids.Add(anchor.Id)))
                    throw new InvalidDataException($"Page '{call.Page}' contains an invalid or duplicate native anchor.");
            }
        }
    }
}

public sealed record NativeNode(string Path, string NativeType, string? Label, Selection? Adopt,
    Dictionary<string, JsonElement> Settings)
{
    internal bool ConfigurationExposed { get; init; }
    internal string? ConfigurationCaption { get; init; }
    internal bool CreateConfigurable { get; init; }
    internal bool DigitalTimer { get; init; }
    internal HashSet<string> ExplicitSettings { get; init; } = [];
    internal string? Variable { get; init; }
    internal Scope Scope { get; init; }
    internal string? LocalOwner { get; init; }
}
public sealed record PageGraph(PageCall Instance, IReadOnlyList<NativeNode> Blocks, IReadOnlyList<Wire> Wires)
{
    internal Dictionary<string, string> SignalSources { get; init; } = [];
    internal Dictionary<string, string> NativePaths { get; init; } = [];
    internal Dictionary<string, string> FunctionPaths { get; init; } = [];
    internal Dictionary<string, PublishedInputBinding> PublishedInputs { get; init; } = [];
    internal Dictionary<string, string> PublishedDrivers { get; init; } = [];
    internal HashSet<string> InactiveInputs { get; init; } = [];
    internal HashSet<string> InactiveOutputs { get; init; } = [];
    internal HashSet<string> Excluded { get; init; } = [];
    internal Dictionary<string, string> WindowOutputs { get; init; } = [];
    internal Dictionary<string, string> Choices { get; init; } = [];
    internal Dictionary<string, (PageCall Writer, string Path, string Pin)> External { get; init; } = [];
}
public sealed record NativeBuild(NativeProject Project, IReadOnlyList<PageGraph> Pages)
{
    public int OmittedBlocks { get; init; }
}

// Only native primitives know Config connector keys. Functions compose them by name.
internal sealed partial record Primitive(NativeBlock Block, string[] RequiredInputs, string[] Keys,
    Dictionary<string, Parameter> Parameters, bool Imported = false, bool PreserveUnused = false)
{
    private static readonly Scalar Bit = new(SignalKind.Boolean);
    private static Field Port(string name) => new(name, Bit);
    private static Primitive Gate(string type, params string[] inputs) =>
        new(new(type, inputs.Select(Port).ToArray(), [Port("Q")]), inputs, [.. inputs, "Q"], []);

    private static Primitive Click(string type)
    {
        string[] timing = type == "LongClick" ? ["Max", "Remanence"] : ["Remanence", "Max"];
        return new(new(type, [Port("InputTrigger"), Port("Reset")], [Port("Q1"), Port("Q2"), Port("Q3"), Port("Q4")]),
            ["InputTrigger"], ["InputTrigger", "Reset", .. timing, "Time", "V1", "V2", "V3", "V4", "Q1", "Q2", "Q3", "Q4", "AQ"],
            new() { ["Max"] = new(SignalKind.Duration), ["Time"] = new(SignalKind.Duration) });
    }

    // The unconnected pins of a mapped controller still belong to Config.
    // OutputAPI is a device protocol endpoint, not a scalar Blueprint signal.
    private static Primitive Shade(string type, params string[] outputs)
    {
        bool single = type == "AutoJalousie";
        static Field Number(string name) => new(name, new Scalar(SignalKind.Number));
        List<Field> inputs = [Port("InputTriggerUp"), Port("InputTriggerDown"), Port("Shade"),
            Port("EndUp"), Port("EndDown"), Port("AutoShade"), Port("ReactAutoShade"), Port("EnAutoShade"),
            Port("Safety"), Port("Stop"), Port("InputTrigger"), Port("InputDisable"),
            Number("ManualPosition"), Number("ManualLamelle"), Number("Gesture")];
        if (single) inputs.Add(Port("Window"));
        Field[] result = single ? [.. outputs.Select(Port), Number("OutputPos"), Number("OutputLPos"),
            Port("OutputAutoShade"), Port("OutputSafety"), Port("OutputLock"), Number("OutputCombined"),
            Number("TargetPos")] : outputs.Select(Number).ToArray();
        var settings = single ? ShadingSettings.Fields.ToDictionary(p => p.Key,
            p => new Parameter(p.Value.Kind) { Inherit = true }) : [];
        return new(new(type, inputs, result), [], ["InputTriggerUp", "InputTriggerDown", .. outputs],
            settings, Imported: true, PreserveUnused: true);
    }

    private static Primitive Timer(bool delay)
    {
        var settings = new Dictionary<string, Parameter> { ["Time"] = new(SignalKind.Duration) };
        if (delay) settings.Add("Delay", new(SignalKind.Duration));
        // Omitted remanence preserves the existing native setting.
        var trigger = delay ? new Field("InputTrigger", new FixedArray(Bit, 2)) : Port("InputTrigger");
        Field[] inputs = delay ? [trigger, Port("Reset")] :
            [trigger, Port("Reset"), new("Time", new Scalar(SignalKind.Number))];
        return new(new(delay ? "OnPulseDelay" : "Monoflop", inputs, [Port("Q")]),
            [delay ? "InputTrigger[0]" : "InputTrigger"],
            delay ? ["InputTrigger", "Reset", "Remanence", "Delay", "Time", "Q"]
                  : ["InputTrigger", "Reset", "Remanence", "Time", "Q"], settings);
    }

    private static readonly Dictionary<string, Primitive> Catalog = new[]
    {
        Gate("And", "I1", "I2"), Gate("Or", "I1", "I2"), Gate("Not", "I"),
        Timer(false), Timer(true),
        Click("LongClick"), Click("MultiClick"),
        new Primitive(new("PushButton2", [Port("InputTriggerOn"), Port("InputTriggerOff"), Port("Reset"), Port("InputDisable")],
            [Port("Q")]), ["InputTriggerOn", "InputTriggerOff"],
            ["InputTriggerOn", "InputTriggerOff", "Reset", "InputDisable", "Remanence", "Q"], [], Imported: true),
        new Primitive(new("Memory", [Port("Input")], [Port("Q")]), ["Input"], ["Input", "Q"], [], Imported: true),
        new Primitive(new("RSFlipFlop", [Port("InputS"), Port("InputTrigger"), Port("InputR")], [Port("Q")]),
            [], ["InputS", "InputTrigger", "InputR", "Remanence", "Q"], []),
        Shade("AutoJalousie", "OutputUp", "OutputDown"), Shade("CentralShade", "OutOpen", "OutClose"),
        new Primitive(new("LightController2", [.. Enumerable.Range(1, 8).Select(n => Port("I" + n)),
            .. Enumerable.Range(1, 8).Select(n => Port("Sel" + n)), Port("Reset"),
            Port("Move"), new("Brightness", new Scalar(SignalKind.Number)),
            new("MoveOn", new Scalar(SignalKind.Number)), new("MoveScene", new Scalar(SignalKind.Number))],
            [.. Enumerable.Range(1, 20).Select(n => Port("AQ" + n)), Port("OutputReset")]),
            ["I1"], ["I1", "Reset", "AQ1"], ControllerSettings.Parameters("LightController2"), Imported: true)
    }.Concat(Additional()).Concat(Extended()).ToDictionary(p => p.Block.Name);

    public static IEnumerable<string> Names => Catalog.Keys;

    public static Primitive Get(string type) => Catalog.TryGetValue(type, out var primitive) ? primitive :
        throw new InvalidDataException($"Unsupported native block '{type}'.");
}
