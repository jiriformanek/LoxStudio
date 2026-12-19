using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// A house name follows the underlying device. A placement records the specific
// Config symbol used as its template so equal device names cannot redirect it.
internal static class HouseReference
{
    internal static bool Supported(NativeObject slot) => slot.Type is "InputRef" or "OutputRef" &&
        slot.ReferenceId != null && slot.ParentId != null && slot.PageId == slot.ParentId;

    internal static string LocalId(string page, NativeObject source) => source.Type == "OutputRef" || source.ParentId == page
        ? source.Id : NativeEmitter.StableId(page, "house/" + source.ReferenceId, "reference");

    internal static NativeProject Materialize(NativeProject source, SubgraphProgram program)
    {
        if (program.Pages?.Values.Any(p => p.HousePlacements?.Count > 0) != true) return source;
        var index = source.Index;
        var symbols = index.Objects.Values.Where(Supported).ToLookup(o => o.ReferenceId!);
        var incoming = new Dictionary<string, List<XElement>>();
        var outgoing = new Dictionary<string, HashSet<string>>();
        var moved = new HashSet<string>();
        var pages = index.Pages.Select(p => p.Id).ToHashSet();
        foreach (var (page, design) in program.Pages)
        foreach (var (device, template) in design.HousePlacements ?? [])
        {
            if (!pages.Contains(page) || !index.Objects.TryGetValue(template, out var slot) ||
                !Supported(slot) || slot.ReferenceId != device || !pages.Contains(slot.ParentId!))
                throw new InvalidDataException("A global reference has changed in Config. Check the original device and page.");
            if (symbols[device].Any(o => o.ParentId == page))
                throw new InvalidDataException($"Use the existing local reference for {slot.Title}.");
            var copy = source.CopyPage(slot.ParentId!).Elements("C").Single(n => (string?)n.Attribute("U") == template);
            if (slot.Type == "InputRef")
            {
                if (copy.Descendants().Any(n => n.Name != "Co" && n.Attribute("U") != null) ||
                    copy.Descendants("In").Any(n => !index.Connectors.TryGetValue((string?)n.Attribute("Input") ?? "", out var pin) ||
                        pin.ObjectId != device))
                    throw new InvalidDataException($"Check the device-side wiring for {slot.Title} in Config.");
                copy.SetAttributeValue("U", LocalId(page, slot));
                foreach (var pin in copy.Elements("Co"))
                    pin.SetAttributeValue("U", NativeEmitter.StableId(page, "house/" + device, (string)pin.Attribute("K")!));
            }
            else
            {
                // Keep the output ID and the device's existing driver connection.
                // Moving its one free symbol is safe. Cloning it would add a writer.
                if (symbols[device].Count() != 1 || !moved.Add(device) || copy.Descendants("In").Any() ||
                    index.Connections.Any(c => c.Source.ObjectId == slot.Id && c.Target.ObjectId != device))
                    throw new InvalidDataException($"{slot.Title} already has a driver or another placement. Use its owning page.");
                if (!outgoing.TryGetValue(slot.ParentId!, out var ids)) outgoing.Add(slot.ParentId!, ids = []);
                ids.Add(template);
            }
            if (!incoming.TryGetValue(page, out var add)) incoming.Add(page, add = []);
            add.Add(copy);
        }
        var changes = new Dictionary<string, Action<XElement>>();
        foreach (var page in incoming.Keys.Union(outgoing.Keys))
            changes.Add(page, element =>
            {
                if (outgoing.TryGetValue(page, out var ids))
                    element.Elements("C").Where(n => ids.Contains((string)n.Attribute("U")!)).Remove();
                if (incoming.TryGetValue(page, out var add))
                {
                    element.Add(add);
                    NativePageLayout.Place(element, add);
                }
            });
        return source.RewritePages(changes);
    }
}
