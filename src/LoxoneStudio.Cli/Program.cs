using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

if (args is not (["inspect" or "validate" or "pages" or "expand", _] or ["export", _, _] or ["rename-page", _, _, _, _]))
{
    Console.Error.WriteLine("""
        loxstudio inspect <source>
        loxstudio validate <source>
        loxstudio pages <source>
        loxstudio export <source> <new-file>
        loxstudio rename-page <source> <page-id> <new-title> <new-file>
        loxstudio expand <graph.json>
        """);
    return args is ["--help"] ? 0 : 2;
}

try
{
    if (args[0] == "expand")
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowOutOfOrderMetadataProperties = true,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };
        var json = File.ReadAllBytes(args[1]);
        var reader = new Utf8JsonReader(json);
        // RespectNullableAnnotations does not cover collection elements.
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Null)
                throw new InvalidDataException("Null values are unsupported. Omit optional graph fields.");
        var program = JsonSerializer.Deserialize<StudioProgram>(json, options)
            ?? throw new InvalidDataException("Empty graph.");
        Print(Expansion.Expand(program));
        return 0;
    }
    var project = NativeProject.Load(args[1]);
    var index = project.Index;
    switch (args[0])
    {
        case "inspect":
            Print(new
            {
                index.FormatVersion, index.ConfigVersion,
                Pages = index.Pages.Count,
                Objects = index.Objects.Count,
                Connectors = index.Connectors.Count,
                Connections = index.Connections.Count,
                index.CrossPageCount, index.ReferenceCount,
                Problems = index.Problems.Count,
                Types = index.Objects.Values.GroupBy(o => o.Type).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count())
            });
            break;
        case "pages":
            var contents = index.Objects.Values.ToLookup(o => o.PageId);
            Print(index.Pages.Select(p => new { p.Id, p.Title, Objects = contents[p.Id].Count() }));
            break;
        case "validate":
            Print(new { Valid = index.Problems.Count == 0, index.Problems });
            break;
        case "rename-page":
        case "export":
            if (index.Problems.Count > 0)
                throw new InvalidDataException("Project has unresolved issues. Run validate for details.");
            if (args[0] == "rename-page")
                project = project.RenamePages(new Dictionary<string, string> { [args[2]] = args[3] });
            project.ExportNew(args[^1]);
            break;
    }
    return index.Problems.Count == 0 ? 0 : 1;
}
catch (JsonException ex)
{
    Console.Error.WriteLine($"Invalid graph at {ex.Path} (line {ex.LineNumber + 1}).");
    return 1;
}
catch (XmlException ex)
{
    Console.Error.WriteLine($"Invalid XML at line {ex.LineNumber}, column {ex.LinePosition}.");
    return 1;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
    or ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static void Print(object value) =>
    Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    }));
