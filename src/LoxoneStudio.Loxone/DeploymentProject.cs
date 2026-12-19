using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

public sealed partial class NativeProject
{
    internal bool SameInstallation(NativeProject source) =>
        Index.FormatVersion == source.Index.FormatVersion &&
        (string?)root.Element("C")?.Attribute("U") is string document &&
        document == (string?)source.root.Element("C")?.Attribute("U") &&
        MiniserverSerial().Equals(source.MiniserverSerial(), StringComparison.OrdinalIgnoreCase);

    // The Studio document is a patch against its original Config project.
    // The running program can already contain an earlier compiled version.
    // Deploy the newly compiled pages onto that server copy, preserving its
    // unedited pages, hardware configuration and archive metadata.
    internal NativeProject ApplyDeployment(NativeProject source, NativeProject desired, SubgraphProgram program)
    {
        if (!SameInstallation(source) || !SameInstallation(desired))
            throw new InvalidDataException("The server and Studio workspace belong to different projects.");

        var edits = new Dictionary<string, Action<XElement>>();
        foreach (var page in source.Index.Pages)
        {
            var before = source.CopyPage(page.Id);
            var after = desired.CopyPage(page.Id);
            if (XNode.DeepEquals(before, after)) continue;
            if (Index.Objects.GetValueOrDefault(page.Id)?.Type != "Page")
                throw new InvalidDataException($"Page {page.Title} is missing on the server. Review the project in Config.");
            edits.Add(page.Id, current =>
            {
                // Preserve page metadata from the server unless Studio changed it.
                foreach (var key in before.Attributes().Select(a => a.Name).Union(after.Attributes().Select(a => a.Name)))
                    if ((string?)before.Attribute(key) != (string?)after.Attribute(key))
                        current.SetAttributeValue(key, (string?)after.Attribute(key));
                current.ReplaceNodes(after.Nodes());
            });
        }

        // Hardware bindings can also change the device-side connector. Carry
        // over just those explicit edits to matching connectors on the server.
        static Dictionary<string, XElement> DevicePins(NativeProject project) => project.root.Descendants("Co")
            .Where(p => p.Parent?.Name == "C" &&
                project.Index.Objects.GetValueOrDefault((string?)p.Parent.Attribute("U") ?? "")?.PageId == null)
            .ToDictionary(p => (string)p.Attribute("U")!);
        var oldPins = DevicePins(source);
        var newPins = DevicePins(desired);
        var connectors = new Dictionary<string, Action<XElement>>();
        foreach (var (id, before) in oldPins)
        {
            if (!newPins.TryGetValue(id, out var after) || XNode.DeepEquals(before, after)) continue;
            if (!Index.Connectors.TryGetValue(id, out var actual) ||
                !source.Index.Connectors.TryGetValue(id, out var expected) ||
                actual.ObjectId != expected.ObjectId || actual.Key != expected.Key)
                throw new InvalidDataException("A hardware connector changed on the server. Review its binding in Config.");
            connectors.Add(id, pin =>
            {
                foreach (var key in before.Attributes().Select(a => a.Name).Union(after.Attributes().Select(a => a.Name)))
                    if ((string?)before.Attribute(key) != (string?)after.Attribute(key))
                        pin.SetAttributeValue(key, (string?)after.Attribute(key));
                pin.ReplaceNodes(after.Nodes());
            });
        }

        var merged = RewritePages(edits, connectors).ApplySecurity(program.Security);
        if (program.DevicePresentation is not { Count: > 0 } presentation) return merged;
        var devices = new Dictionary<string, Action<XElement>>();
        foreach (var (id, properties) in presentation)
        {
            if (merged.Index.Objects.GetValueOrDefault(id)?.Type != source.Index.Objects.GetValueOrDefault(id)?.Type ||
                merged.PresentationOf(id) == null)
                throw new InvalidDataException("An app device changed on the server. Review its presentation settings.");
            devices.Add(id, node =>
            {
                foreach (var (key, value) in properties) AppPresentation.Apply(merged, node, key, value);
            });
        }
        return merged.RewritePages(new Dictionary<string, Action<XElement>>(), devices: devices);
    }
}
