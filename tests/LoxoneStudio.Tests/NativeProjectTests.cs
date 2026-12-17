using System.Security.Cryptography;
using System.Text;
using System.Xml;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class NativeProjectTests
{
    private const string Fixture = """
        <?xml version='1.0' encoding='utf-8'?>
        <ControlList Version="285"><C Type="Document" U="document">
          <C Type="Page" U="b" Title = 'B'>
            <C Type="OutputRef" U="out" Ref="device">
              <Co K="I" U="input" Nc="2"><In Input="q1"/><In Input="q2"/></Co>
            </C>
          </C>
          <C Type="Page" U="a" Title="A">
            <C Type="FutureBlock" U="source">
              <Co K="Q" U="q1"/><Co K="AQ" U="q2"/>
              <VendorData title="A" cmd="x &amp; y&#xD;&#xA;"><![CDATA[<raw/>]]></VendorData>
            </C>
          </C>
          <!-- opaque -->
          <C Type="VirtualOutCmd" U="device" Title="A"/>
        </C></ControlList>
        """;

    private static NativeProject Read(string xml) => NativeProject.Parse(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void ResolvesForwardReferencesAndMultipleSources()
    {
        var index = Read(Fixture).Index;
        Assert.Empty(index.Problems);
        Assert.Equal(2, index.CrossPageCount);
        Assert.Equal(["q1", "q2"], index.Connections.Select(c => c.Source.Id));
        Assert.All(index.Connections, c => Assert.Equal("out", c.Target.ObjectId));
        Assert.Equal("device", index.Objects["out"].ReferenceId);
    }

    [Theory]
    [InlineData("\n", false)]
    [InlineData("\r\n", true)]
    [InlineData("\r", false)]
    public void RenamingPagesPreservesEveryOtherByte(string newline, bool bom)
    {
        var text = (bom ? "\uFEFF" : "") + Fixture.ReplaceLineEndings(newline);
        var source = Read(text);
        var renamed = source.RenamePages(new Dictionary<string, string>
        {
            ["a"] = "Stínění", ["b"] = "💡 A & <B> ' \""
        });
        var expected = text.Replace("Title = 'B'", "Title = '💡 A &amp; &lt;B&gt; &apos; &quot;'")
            .Replace("U=\"a\" Title=\"A\"", "U=\"a\" Title=\"Stínění\"");
        Assert.Equal(Encoding.UTF8.GetBytes(expected), renamed.ToBytes());
        Assert.Equal(Encoding.UTF8.GetBytes(text), source.ToBytes());
        Assert.Equal(source.Index.Connections, renamed.Index.Connections);
    }

    [Theory]
    [InlineData("Ref=\"device\"", "Ref=\"bad\"", "UnresolvedReference")]
    [InlineData("Ref=\"device\"", "", "MissingReference")]
    [InlineData("Input=\"q2\"", "Input=\"bad\"", "UnresolvedInput")]
    [InlineData("Nc=\"2\"", "Nc=\"0\"", "ConnectionCountMismatch")]
    public void BrokenReferencesBlockEdits(string existing, string replacement, string code)
    {
        var project = Read(Fixture.Replace(existing, replacement));
        Assert.Equal(code, Assert.Single(project.Index.Problems).Code);
        Assert.Throws<InvalidOperationException>(() => project.RenamePages(new Dictionary<string, string> { ["a"] = "X" }));
    }

    [Theory]
    [InlineData("U=\"a\"", "U=\"b\"")]
    [InlineData("U=\"q1\"", "U=\"q2\"")]
    public void DuplicateIdentifiersAreRejected(string existing, string replacement) =>
        Assert.Throws<InvalidDataException>(() => Read(Fixture.Replace(existing, replacement)));

    [Theory]
    [InlineData("a", "B")]
    [InlineData("a", "  ")]
    [InlineData("a", "Line\nbreak")]
    [InlineData("absent", "new page")]
    public void RejectsInvalidPageMappings(string id, string name) =>
        Assert.Throws<ArgumentException>(() => Read(Fixture).RenamePages(new Dictionary<string, string> { [id] = name }));

    [Fact]
    public void RejectsUnexpectedXmlAndExternalEntities()
    {
        Assert.Throws<InvalidDataException>(() => Read("<Other/>"));
        Assert.Throws<XmlException>(() => Read("<!DOCTYPE x SYSTEM 'file:///never'><x/>"));
    }

    [Fact]
    public void ConfirmedEditorExportReplacesOnlyTheChosenOutput()
    {
        var folder = Directory.CreateTempSubdirectory("LoxoneExport");
        var source = Path.Combine(folder.FullName, "Source.Loxone");
        var target = Path.Combine(folder.FullName, "Compiled.Loxone");
        try
        {
            var original = Read(Fixture);
            original.ExportNew(source);
            original.ExportCompiled(target, source);
            var revised = original.RenamePages(new Dictionary<string, string> { ["a"] = "Longer title" });
            revised.ExportCompiled(target, source);
            Assert.Equal(revised.ToBytes(), NativeProject.Load(target).ToBytes());
            original.ExportCompiled(target, source);
            Assert.Equal(original.ToBytes(), NativeProject.Load(target).ToBytes());
            Assert.Throws<InvalidDataException>(() => revised.ExportCompiled(Path.Combine(folder.FullName, ".", "Source.Loxone"), source));
            Assert.Throws<InvalidDataException>(() => revised.ExportCompiled(target + ".json", source));
            Assert.Equal(original.ToBytes(), File.ReadAllBytes(source));
            Assert.Equal(2, folder.GetFiles().Length);
        }
        finally
        {
            File.Delete(target);
            File.Delete(source);
            folder.Delete();
        }
    }

    [Fact]
    public void ExportNewCannotOverwriteAnyFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            Assert.Throws<IOException>(() => Read(Fixture).ExportNew(path));
            Assert.Empty(File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CopiesDoNotLeakMutableSourceBytes()
    {
        var input = Encoding.UTF8.GetBytes(Fixture);
        var project = NativeProject.Parse(input);
        input[0] = 0;
        project.ToBytes()[0] = 0;
        Assert.Equal(Fixture, Encoding.UTF8.GetString(project.ToBytes()));
    }
}

public partial class SampleTests
{
    // Keep the private fixture outside the build output and source repository.
    private static readonly string? SamplePath = Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE");

    private sealed class SampleFactAttribute : FactAttribute
    {
        public SampleFactAttribute()
        {
            if (string.IsNullOrEmpty(SamplePath)) Skip = "Set LOXONESTUDIO_SAMPLE to the original integration fixture.";
        }
    }

    [SampleFact]
    public void FullInventoryAndNativeExportAreLossless()
    {
        var original = File.ReadAllBytes(SamplePath!);
        var project = NativeProject.Load(SamplePath!);
        var index = project.Index;
        Assert.Equal("17031123", index.ConfigVersion);
        Assert.Empty(index.Problems);
        Assert.Equal(49, index.Pages.Count);
        Assert.Equal(2508, index.Objects.Count);
        Assert.Equal(11721, index.Connectors.Count);
        Assert.Equal(2379, index.Connections.Count);
        Assert.Equal(150, index.CrossPageCount);
        Assert.Equal(634, index.ReferenceCount);
        Assert.Equal(41, index.Objects.Values.Count(o => o.Type == "VirtualIn"));
        Assert.Equal(13, index.Objects.Values.Count(o => o.Type == "VirtualHttpInCmd"));
        Assert.Equal(7, index.Objects.Values.Count(o => o.Type == "VirtualOutCmd"));
        Assert.Equal(3, index.Objects.Values.Count(o => o.Type == "ModbusDev"));
        Assert.Single(index.Objects.Values, o => o.Type == "Code16");

        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.Loxone");
        try
        {
            project.ExportNew(path);
            Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
            Assert.Empty(NativeProject.Load(path).Index.Problems);
        }
        finally { File.Delete(path); }

        var page = Assert.Single(index.Pages, p => p.Title == "103");
        var edited = project.RenamePages(new Dictionary<string, string> { [page.Id] = "103 • Test" });
        Assert.Equal(index.Connections, edited.Index.Connections);
        Assert.Empty(edited.Index.Problems);
        var restored = edited.RenamePages(new Dictionary<string, string> { [page.Id] = "103" });
        Assert.True(original.AsSpan().SequenceEqual(restored.ToBytes()));
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(File.ReadAllBytes(SamplePath!)));
    }
}
