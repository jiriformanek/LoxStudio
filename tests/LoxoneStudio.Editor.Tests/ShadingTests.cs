using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

public class ShadingTests
{
    private sealed class SampleFactAttribute : FactAttribute
    {
        public SampleFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")))
                Skip = "Set LOXONESTUDIO_SAMPLE to run the private integration test.";
        }
    }

    [SampleFact]
    public void RecoversFourShadesKeepingOtherControlsAndConnectionsIntact()
    {
        var source = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var doc = new BlueprintDocument(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "shading.json")));
        foreach (var function in new[] { "RoomShade", "GroupShade" })
        {
            doc.Active = function;
            var batch = new InstanceBatch(doc, source);
            var results = batch.Discovery().Scan();
            string[] pages = function == "RoomShade" ? ["206", "208"] : ["205", "207"];
            var selected = pages.Select(title => results.Single(r => r.Title == title)).ToArray();
            foreach (var match in selected)
                Assert.True(match.Ready, $"{match.Title} — {match.Detail}");
            batch.ImportPages(selected);
            doc.Change(() => doc.ReplaceInstances(batch.Prepare()));
        }
        var program = SubgraphProgram.Parse(doc.Program.ToJson());
        Assert.Equal(4, program.Instances.Count);
        foreach (var call in program.Instances)
        {
            Assert.Equal(3, call.Inputs.Count);
            Assert.Equal(call.Function == "RoomShade" ? 2 : 0, call.Outputs.Count);
            if (call.Page == "207") Assert.Equal(0.35m, call.Args["hold"].GetDecimal());
            else Assert.Empty(call.Args);
        }
        var result = SubgraphCompiler.Compile(source, program);
        Assert.All(result.Pages, p => Assert.Equal(7, p.Blocks.Count));
        Assert.Empty(result.Project.Index.Problems);
        static XElement Xml(NativeProject project) => XElement.Load(new MemoryStream(project.ToBytes()));
        Assert.True(XNode.DeepEquals(Xml(source), Xml(result.Project)), "Import must preserve all native settings and wiring.");
        program.Functions["ShadeButton"].Parameters["pulse"] =
            new(Core.SignalKind.Duration, JsonSerializer.SerializeToElement(0.15m));
        var edited = SubgraphCompiler.Compile(source, program).Project;
        var changed = edited.Index.Connectors.Values.Where(c => c != source.Index.Connectors[c.Id]).ToArray();
        Assert.Equal(16, changed.Length);
        Assert.All(changed, c =>
        {
            Assert.Equal("Time", c.Key);
            Assert.Equal("0.15", c.DefaultValue);
            Assert.Contains(source.Index.Objects[c.ObjectId].Type, new[] { "LongClick", "MultiClick" });
        });
        Assert.Equal(source.Index.Connections.Select(c => (c.Source.Id, c.Target.Id)),
            edited.Index.Connections.Select(c => (c.Source.Id, c.Target.Id)));
    }
}
