using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

if (!(args is ["import", _, _, _, _, _, ..] && args.Length % 2 == 0) &&
    args is not (["test" or "cost" or "library", _] or ["code", _, _] or
    ["sync" or "read-code", _, _, _, _] or ["migrate", _, _, _] or ["inspect" or "validate" or "pages" or "expand" or "preview", _] or ["export" or "bindings", _, _] or
    ["rename-page" or "import-repeated", _, _, _, _] or ["compile-lighting" or "compile", _, _, _]))
{
    Console.Error.WriteLine("""
        loxstudio library <source>
        loxstudio migrate <source> <library.json> <new.json>
        loxstudio sync <previous> <updated> <program.json> <new.json>
        loxstudio test <program.json>
        loxstudio cost <program.json>
        loxstudio code <program.json> <function>
        loxstudio read-code <program.json> <function> <code.txt> <new.json>
        loxstudio inspect <source>
        loxstudio validate <source>
        loxstudio pages <source>
        loxstudio bindings <source> <page-title>
        loxstudio export <source> <new-file>
        loxstudio rename-page <source> <page-id> <new-title> <new-file>
        loxstudio expand <graph.json>
        loxstudio preview <program.json>
        loxstudio import <source> <program.json> <new.json> <page> <function> [<page> <function> ...]
        loxstudio import-repeated <source> <program.json> <new.json> <function>
        loxstudio compile <source> <program.json> <new-file>
        loxstudio compile-lighting <source> <lighting-plan.json> <new-file>
        """);
    return args is ["--help"] ? 0 : 2;
}

try
{
    static T ReadJson<T>(string path) where T : class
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
        var json = File.ReadAllBytes(path);
        var reader = new Utf8JsonReader(json);
        // RespectNullableAnnotations does not cover collection elements.
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Null)
                throw new InvalidDataException("Null values are unsupported. Omit optional graph fields.");
        return JsonSerializer.Deserialize<T>(json, options)
            ?? throw new InvalidDataException("Empty graph.");
    }
    static void SaveNew(SubgraphProgram program, string file)
    {
        var data = program.ToJson();
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        output.Write(data);
    }
    if (args[0] is "code" or "read-code" or "test" or "cost")
    {
        var program = SubgraphProgram.Load(args[1]);
        if (args[0] == "code") Console.Write(BlueprintCode.Write(program, args[2]));
        else if (args[0] == "read-code") SaveNew(BlueprintCode.Read(program, args[2], File.ReadAllText(args[3])), args[4]);
        else if (args[0] == "cost") Print(GraphOptimizer.Estimate(program));
        else
        {
            var results = ScenarioRunner.Run(program);
            Print(results);
            return results.Length > 0 && results.All(t => t.Passed) ? 0 : 1;
        }
        return 0;
    }
    if (args[0] == "expand")
    {
        Print(Expansion.Expand(ReadJson<StudioProgram>(args[1])));
        return 0;
    }
    if (args[0] == "preview")
    {
        Print(SubgraphCompiler.Preview(SubgraphProgram.Load(args[1])));
        return 0;
    }
    var project = NativeProject.Load(args[1]);
    var index = project.Index;
    switch (args[0])
    {
        case "library":
            Print(BlockLibrary.Inspect(project));
            break;
        case "sync":
            var sync = HardwareSync.Compare(project, NativeProject.Load(args[2]), SubgraphProgram.Load(args[3]));
            Print(sync.Changes);
            if (!sync.CanApply) return 1;
            SaveNew(sync.Program, args[4]);
            break;
        case "migrate":
            var migration = HouseMigration.Scan(project, SubgraphProgram.Load(args[2]));
            var selected = migration.Groups.SelectMany(g => g.Calls).ToArray();
            Print(new { Groups = migration.Groups.Select(g => new { g.Function, Instances = g.Calls.Length, g.Variants }),
                Review = migration.Review.Length, Instances = selected.Length });
            if (selected.Length == 0) return 1;
            SaveNew(migration.Select(project, selected), args[3]);
            break;
        case "import-repeated":
        case "import":
            var template = SubgraphProgram.Load(args[2]);
            var calls = template.Instances.ToList();
            int skipped = 0;
            if (args[0] == "import-repeated")
            {
                foreach (var candidate in WiringMatcher.Repetitions(project, template, args[4]))
                {
                    if (calls.Any(c => c.Page == candidate.Page && (c.Anchor == null || c.Anchor.Id == candidate.Anchor!.Id)))
                    {
                        skipped++;
                        continue;
                    }
                    try { calls.Add(WiringMatcher.Import(project, template, candidate)); }
                    catch (InvalidDataException ex)
                    {
                        skipped++;
                        Console.Error.WriteLine($"Skipped candidate {calls.Count - template.Instances.Count + skipped} — {ex.Message}");
                    }
                }
                if (calls.Count == template.Instances.Count) throw new InvalidDataException("No new matching instances.");
            }
            else for (int i = 4; i < args.Length; i += 2)
            {
                var call = new PageCall(args[i], args[i + 1], [], []);
                if (calls.Any(c => c.Page == call.Page))
                    throw new InvalidDataException($"Page {call.Page} is already mapped.");
                try { calls.Add(WiringMatcher.Import(project, template, call)); }
                catch (InvalidDataException ex) { throw new InvalidDataException($"Page {call.Page} — {ex.Message}", ex); }
            }
            var imported = template with { Instances = calls };
            // Validate all calls together before creating a private file containing device IDs.
            var check = SubgraphCompiler.Compile(project, imported);
            var data = imported.ToJson();
            using (var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write)) output.Write(data);
            Print(new { Imported = calls.Count - template.Instances.Count, Skipped = skipped, Total = check.Pages.Count });
            break;
        case "compile":
            var compiled = SubgraphCompiler.Compile(project, SubgraphProgram.Load(args[2]));
            compiled.Project.ExportNew(args[3]);
            Print(new
            {
                Pages = compiled.Pages.Select(p => p.Instance.Page).Distinct(), Instances = compiled.Pages.Count,
                Blocks = compiled.Pages.Sum(p => p.Blocks.Count), Wires = compiled.Pages.Sum(p => p.Wires.Count),
                compiled.OmittedBlocks,
                Connections = compiled.Project.Index.Connections.Count,
                Problems = compiled.Project.Index.Problems.Count
            });
            break;
        case "compile-lighting":
            var plan = ReadJson<LightingPlan>(args[2]);
            var build = LightingCompiler.Compile(project, plan);
            build.Project.ExportNew(args[3]);
            Print(new
            {
                Pages = plan.Rooms.Select(r => r.Page),
                Blocks = build.Graph.Blocks.Count, Wires = build.Graph.Wires.Count,
                Connections = build.Project.Index.Connections.Count,
                Problems = build.Project.Index.Problems.Count
            });
            break;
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
        case "bindings":
            if (index.Problems.Count > 0)
                throw new InvalidDataException("Project has unresolved issues. Run validate for details.");
            var pages = index.Pages.Where(p => p.Title == args[2]).ToArray();
            if (pages.Length != 1) throw new InvalidDataException("Expected one matching page title.");
            var pins = index.Connectors.Values.ToLookup(p => p.ObjectId);
            Print(index.Objects.Values
                .Where(o => o.ParentId == pages[0].Id && o.Type is "InputRef" or "OutputRef")
                .OrderBy(o => o.Id, StringComparer.Ordinal)
                .Select(o =>
                {
                    var device = index.Objects[o.ReferenceId!];
                    bool input = o.Type == "InputRef";
                    return new
                    {
                        Direction = input ? "input" : "output", device.Title, device.Type, o.Id,
                        Pins = pins[o.Id].Select(p => p.Key)
                            .Where(k => input ? k is "Q" or "AQ" : k is "I" or "AI").Order()
                    };
                }));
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
    Console.Error.WriteLine($"Invalid graph at {ex.Path} (line {ex.LineNumber + 1}). {ex.Message}");
    return 1;
}
catch (XmlException ex)
{
    Console.Error.WriteLine($"Invalid XML at line {ex.LineNumber}, column {ex.LinePosition}.");
    return 1;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
    or ArgumentException or InvalidOperationException or KeyNotFoundException or ArithmeticException)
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
