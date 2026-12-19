using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// A presentation override belongs to one native block identity, even when
// the block is inside a shared function. Never copy user/group permissions.
internal static class AppPresentation
{
    internal static readonly Dictionary<string, string> Fields = new()
    {
        ["Visu"] = "Show in app", ["Desc"] = "App description", ["Pr"] = "Room",
        ["Cr"] = "Category", ["IconV"] = "Icon", ["UseInFav"] = "Favourite",
        ["Rating"] = "Rating", ["Unit"] = "Value format", ["StateOnly"] = "Status only"
    };

    private static XElement? Container(XElement node, string key) => key switch
    {
        "Desc" => node,
        "Unit" or "StateOnly" => node.Element("Display"),
        _ => node.Element("IoData")
    };

    internal static string? Read(XElement node, string key) => (string?)Container(node, key)?.Attribute(key);

    internal static void Apply(NativeProject project, XElement node, string key, string value)
    {
        if (!Fields.ContainsKey(key) || node.Element("IoData") == null || Container(node, key) is not { } target)
            throw new InvalidDataException("This block has no matching app presentation setting in Config.");
        if (value.Length != 0)
        {
            bool valid = key switch
            {
                "Visu" or "UseInFav" or "StateOnly" => value == "true",
                "Pr" => project.Index.Objects.GetValueOrDefault(value)?.Type == "Place",
                "Cr" => project.Index.Objects.GetValueOrDefault(value)?.Type == "Category",
                "Rating" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int rank) && rank is >= 0 and <= 10,
                "IconV" => project.AppIcons.ContainsKey(value),
                "Desc" or "Unit" => !value.Any(char.IsControl),
                _ => false
            };
            if (!valid) throw new InvalidDataException($"Invalid app setting for {Fields[key]}. Check the source project.");
            XmlConvert.VerifyXmlChars(value);
        }
        // Config 285 omits false flags and unset assignments.
        target.SetAttributeValue(key, value.Length == 0 ? null : value);
    }
}

internal sealed record AppTile(NativeObject Object, string Name, string RoomId, string Room,
    string CategoryId, string Category, bool Favourite, bool Central, int Rating, string? Icon,
    bool StatusOnly, string? Unit, string? Target, bool Scheduled);

public sealed partial class NativeProject
{
    internal string AppTitle => (string?)root.Element("C")?.Attribute("Title") ?? "";
    private HashSet<string>? appVisibleIds;
    internal IReadOnlySet<string> AppVisibleIds => appVisibleIds ??= root.Descendants("C")
        .Where(n => AppPresentation.Read(n, "Visu") == "true")
        .Select(n => (string?)n.Attribute("U")).OfType<string>().ToHashSet();

    internal AppTile[] VisibleTiles()
    {
        var central = root.Descendants("C").Where(n => (string?)n.Attribute("Type") == "Place" &&
            (string?)n.Attribute("PType") == "4").Select(n => (string)n.Attribute("U")!).ToHashSet();
        return root.Descendants("C").Where(n => AppPresentation.Read(n, "Visu") == "true").Select(node =>
        {
            string? Field(string key) => AppPresentation.Read(node, key);
            var obj = Index.Objects[(string)node.Attribute("U")!];
            string Name(string id) => Index.Objects.GetValueOrDefault(id)?.Title ?? "Unassigned";
            var room = Field("Pr") ?? "";
            var category = Field("Cr") ?? "";
            var caption = string.IsNullOrWhiteSpace(Field("Desc")) ? obj.Title : Field("Desc")!;
            var target = obj.Type is "IRoomcontrol" or "HeatIRoomController2"
                ? (string?)node.Elements("Co").FirstOrDefault(c => (string?)c.Attribute("K") == "TComfort")?.Attribute("Def") : null;
            return new AppTile(obj, string.IsNullOrWhiteSpace(caption) ? obj.Type : caption,
                room, Name(room), category, Name(category), Field("UseInFav") == "true", central.Contains(room),
                int.TryParse(Field("Rating"), out var rating) ? rating : 0, Field("IconV"), Field("StateOnly") == "true",
                Field("Unit"), target, WeeklySchedule.Has(node));
        }).OrderByDescending(t => t.Rating).ToArray();
    }

    // Only the presentation fields are needed by the editor. Device commands
    // and connection details must stay in the native project.
    internal XElement? PresentationOf(string id)
    {
        var item = root.Descendants("C").FirstOrDefault(n => (string?)n.Attribute("U") == id);
        if (item?.Element("IoData") is not { } io) return null;
        var display = item.Element("Display");
        return new XElement("C", item.Attribute("Desc"), new XElement("IoData", io.Attributes()),
            display == null ? null : new XElement("Display", display.Attributes()));
    }

    private Dictionary<string, string>? appIcons;
    internal IReadOnlyDictionary<string, string> AppIcons => appIcons ??= ReadAppIcons();

    private Dictionary<string, string> ReadAppIcons()
    {
        var icons = new Dictionary<string, string>();
        foreach (var node in root.Descendants("C"))
        {
            var title = (string?)node.Attribute("Title");
            if (string.IsNullOrEmpty(title)) continue;
            var id = (string?)node.Attribute("Type") switch
            {
                "Place" or "Category" => (string?)node.Attribute("Icon"),
                "Icon" => (string?)node.Attribute("U"),
                _ => (string?)node.Element("IoData")?.Attribute("IconV")
            };
            // Config groups the last 16 hex digits together, unlike System.Guid.
            if (id is { Length: > 0 }) icons.TryAdd(id, title);
        }
        return icons;
    }
}
