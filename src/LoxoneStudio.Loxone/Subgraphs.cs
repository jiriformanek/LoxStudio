using System.Text.Json;
using System.Text.Json.Serialization;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record SubgraphProgram(Dictionary<string, Subgraph> Functions, IReadOnlyList<PageCall> Instances)
{
    public static SubgraphProgram Load(string path) => Parse(File.ReadAllBytes(path));
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Options);

    public static SubgraphProgram Parse(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[3..];
        var reader = new Utf8JsonReader(json);
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Null)
                throw new InvalidDataException("Omit optional fields instead of using null.");

        return JsonSerializer.Deserialize<SubgraphProgram>(json, Options)
            ?? throw new InvalidDataException("Missing subgraph program.");
    }

    private static readonly JsonSerializerOptions Options = new()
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
    public Dictionary<string, Parameter> Parameters { get; init; } = [];
    public Dictionary<string, NodePosition>? Layout { get; init; }
}

public sealed record NodePosition(double X, double Y);
public sealed record Parameter(SignalKind Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Default = default);
public sealed record Selection(bool? Remanent = null, string? Title = null, string? Id = null);
public sealed record Node(string? Native = null, string? Call = null, string? Label = null, Selection? Adopt = null)
{
    public Dictionary<string, JsonElement> Args { get; init; } = [];
}

// Id identifies a reference on a page. DeviceId explicitly selects its hardware endpoint.
public sealed record Binding(string Type, string Pin, string? Id = null, string? DeviceId = null);
public sealed record PageCall(string Page, string Function, Dictionary<string, Binding> Inputs,
    Dictionary<string, Binding> Outputs)
{
    public Dictionary<string, JsonElement> Args { get; init; } = [];
}

public sealed record NativeNode(string Path, string NativeType, string? Label, Selection? Adopt,
    Dictionary<string, JsonElement> Settings);
public sealed record PageGraph(PageCall Instance, IReadOnlyList<NativeNode> Blocks, IReadOnlyList<Wire> Wires);
public sealed record NativeBuild(NativeProject Project, IReadOnlyList<PageGraph> Pages);

// Only native primitives know Config connector keys. Functions compose them by name.
internal sealed record Primitive(NativeBlock Block, string[] RequiredInputs, string[] Keys,
    Dictionary<string, Parameter> Parameters, bool Imported = false)
{
    private static readonly Scalar Bit = new(SignalKind.Boolean);
    private static Field Port(string name) => new(name, Bit);
    private static Primitive Gate(string type, params string[] inputs) =>
        new(new(type, inputs.Select(Port).ToArray(), [Port("Q")]), inputs, [.. inputs, "Q"], []);

    private static Primitive Timer(bool delay)
    {
        var settings = new Dictionary<string, Parameter> { ["Time"] = new(SignalKind.Duration) };
        if (delay) settings.Add("Delay", new(SignalKind.Duration));
        // Omitted remanence preserves the existing native setting.
        var trigger = delay ? new Field("InputTrigger", new FixedArray(Bit, 2)) : Port("InputTrigger");
        return new(new(delay ? "OnPulseDelay" : "Monoflop", [trigger, Port("Reset")], [Port("Q")]),
            [delay ? "InputTrigger[0]" : "InputTrigger"],
            delay ? ["InputTrigger", "Reset", "Remanence", "Delay", "Time", "Q"]
                  : ["InputTrigger", "Reset", "Remanence", "Time", "Q"], settings);
    }

    private static readonly Dictionary<string, Primitive> Catalog = new[]
    {
        Gate("And", "I1", "I2"), Gate("Or", "I1", "I2"), Gate("Not", "I"),
        Timer(false), Timer(true),
        new Primitive(new("LightController2", [Port("I1"), Port("Reset")], [Port("AQ1")]),
            ["I1"], ["I1", "Reset", "AQ1"], [], Imported: true)
    }.ToDictionary(p => p.Block.Name);

    public static IEnumerable<string> Names => Catalog.Keys;

    public static Primitive Get(string type) => Catalog.TryGetValue(type, out var primitive) ? primitive :
        throw new InvalidDataException($"Unsupported native block '{type}'.");
}
