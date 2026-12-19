using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal static class RoomSections
{
    internal static readonly string[] Names = ["Lights", "Shades", "Heat", "Audio", "Others"];
    internal static Dictionary<string, string> Categories(SubgraphProgram program) =>
        program.RoomCategories ?? Names.ToDictionary(n => n, n => n == "Heat" ? "Heating" : n);
    internal static string Label(SubgraphProgram program, string id) =>
        Categories(program).GetValueOrDefault(id) ?? (id == "Heat" ? "Heating" : id);

    private static string Words(string value) => new(value.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
        .Select(char.ToLowerInvariant).ToArray());

    private static string? Purpose(string text)
    {
        if (Regex.IsMatch(text, @"\b(shad|blind|jalous|shutter|awning|zaluz|zal\b|markyz|rolet|stinen)")) return "Shades";
        if (Regex.IsMatch(text, @"\b(heat|hvac|thermostat|radiator|temperature|topen|primotop|podlah|zebri|teplot|temperac)")) return "Heat";
        if (Regex.IsMatch(text, @"\b(light|lighting|lamp|svetl|sv\b|led\b|osvet|strop|zrcadlo|stmivan)")) return "Lights";
        if (Regex.IsMatch(text, @"\b(music|audio|speaker|stereo|reproduktor|hudb|tts\b)")) return "Audio";
        if (Regex.IsMatch(text, @"\bodtahu")) return "Others";
        return null;
    }

    private static string? Seed(PageBlock block, string? sourcePurpose, SubgraphProgram program, ProjectIndex index)
    {
        if (block.Asset != null) return block.Asset.Kind switch
        {
            "Buttons" or RoomAsset.Motion or RoomAsset.Published or RoomAsset.Mapping => Purpose(Words(block.Title)) ?? sourcePurpose,
            RoomAsset.Temperature => "Heat",
            "Audio" or "Lights" or "Heat" => block.Asset.Kind,
            _ => "Shades"
        };
        if (block.Call != null)
        {
            var category = program.Functions[block.Call.Name].Category ?? "";
            return Purpose(Words(category)) ?? Purpose(Words(block.Call.Name)) ??
                block.Call.Graph.Blocks.Select(b => Controller(b.NativeType)).FirstOrDefault(s => s != null) ?? sourcePurpose;
        }
        var kind = Controller(block.Type);
        if (kind != null) return kind;
        if (index.Objects[block.Id].ReferenceId is { } device && index.Objects.TryGetValue(device, out var hardware)
            && hardware.Type is "AudioGroup" or "AudioOut") return "Audio";
        // Dedicated music pages also contain timers, alarms and shared buttons.
        // On mixed pages let the wiring decide what a button labelled "repro" controls.
        if (sourcePurpose == "Audio") return "Audio";
        return Purpose(Words(block.Title)) ?? sourcePurpose;
    }

    internal static string? Controller(string type) => type switch
    {
        "AutoJalousie" or "CentralShade" or "Jalousie" => "Shades",
        "LightController" or "LightController2" or "Dimmer" or "CentralLight" => "Lights",
        "IRoomcontrol" or "HeatIRoomController2" or "HVACController" or "HeatingCurve" => "Heat",
        "MusicPlayer" or "CentralMusic" or "AudioGroup" or "AudioOut" => "Audio",
        _ => null
    };

    internal static void Sort(PageScene scene, StudioPage room, SubgraphProgram program)
    {
        scene.Room = room;
        var purposes = scene.Captions.Keys.ToDictionary(id => id, id => Purpose(Words(scene.Project.Index.Objects[id].Title ?? "")));
        scene.Captions.Clear();
        var edges = scene.Wires.Select(w => (From: scene.Ports[w.From].Block, To: scene.Ports[w.To].Block)).ToArray();
        var parents = edges.ToLookup(e => e.To, e => e.From);
        var children = edges.ToLookup(e => e.From, e => e.To);
        var queue = new PriorityQueue<(string Key, string Name), (int Cost, int Order)>();
        int order = 0;
        foreach (var (id, block) in scene.Blocks)
        {
            // A spare temperature reference alone does not mean the room has heating.
            if (block.Type == "InputRef" && !children.Contains(id) && !parents.Contains(id) &&
                Regex.IsMatch(Words(block.Title), @"\b(temperature|teplot)")) continue;
            if (Seed(block, purposes[scene.Sources[id]], program, scene.Project.Index) is { } name)
                queue.Enqueue((id, name), (0, order++));
        }

        // Timers and gates usually serve their downstream controller. Stop
        // propagation at another known block, including a different controller.
        while (queue.TryDequeue(out var item, out var rank))
        {
            if (!scene.BlockSections.TryAdd(item.Key, item.Name)) continue;
            foreach (var id in parents[item.Key]) queue.Enqueue((id, item.Name), (rank.Cost + 2, order++));
            foreach (var id in children[item.Key]) queue.Enqueue((id, item.Name), (rank.Cost + 3, order++));
        }
        foreach (var id in scene.Blocks.Keys)
        {
            scene.BlockSections.TryAdd(id, "Others");
            if (room.BlockSections?.GetValueOrDefault(id) is { } choice && Categories(program).ContainsKey(choice))
                scene.BlockSections[id] = choice;
        }
        foreach (string name in Categories(program).Keys)
            if (scene.BlockSections.ContainsValue(name)) scene.Captions.Add(name, Label(program, name));
    }
}
