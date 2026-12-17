namespace LoxoneStudio.Editor;

internal static class BlockNames
{
    internal static string Display(string type) => type switch
    {
        "AutoJalousie" => "Automatic Shading",
        "CentralShade" => "Central Shading",
        _ => type
    };

    internal static string Search(string type) => type is "AutoJalousie" or "CentralShade"
        ? $"{Display(type)} {type} blinds shades shutters žaluzie stínění" : type;

    internal static string Title(string type, string id, string? label)
    {
        if (label != null) return label;
        if (type is not ("AutoJalousie" or "CentralShade") ||
            !id.StartsWith(type, StringComparison.OrdinalIgnoreCase) || !id[type.Length..].All(char.IsDigit)) return id;
        return Display(type) + (id.Length > type.Length ? " " + id[type.Length..] : "");
    }
}
