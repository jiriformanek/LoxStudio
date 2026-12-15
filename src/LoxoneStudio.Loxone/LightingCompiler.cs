using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record InputBinding(string Source, string Pin);
public sealed record LightingRoom(string Page, InputBinding Button, InputBinding Motion,
    decimal StartDelaySeconds, decimal TimeoutSeconds);
public sealed record LightingPlan(decimal MotionPulseSeconds, decimal TimerPulseSeconds,
    IReadOnlyList<LightingRoom> Rooms);
public sealed record LightingBuild(NativeProject Project, ExpandedGraph Graph);

/// <summary>Compatibility adapter for the original compile-lighting command.</summary>
public static class LightingCompiler
{
    public static LightingBuild Compile(NativeProject source, LightingPlan plan)
    {
        using var stream = typeof(LightingCompiler).Assembly.GetManifestResourceStream("lighting.json")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var template = SubgraphProgram.Parse(buffer.ToArray());
        var calls = plan.Rooms.Select(room => new PageCall(room.Page, "RoomLight",
            new() { ["button"] = new(room.Button.Source, room.Button.Pin),
                    ["motion"] = new(room.Motion.Source, room.Motion.Pin) },
            new() { ["lamp"] = new("Actor", "AI") })
        {
            Args = new()
            {
                ["startDelay"] = JsonSerializer.SerializeToElement(room.StartDelaySeconds),
                ["timeout"] = JsonSerializer.SerializeToElement(room.TimeoutSeconds),
                ["motionPulse"] = JsonSerializer.SerializeToElement(plan.MotionPulseSeconds),
                ["timerPulse"] = JsonSerializer.SerializeToElement(plan.TimerPulseSeconds)
            }
        }).ToArray();
        var result = SubgraphCompiler.Compile(source, template with { Instances = calls });
        var blocks = new List<Block>();
        var wires = new List<Wire>();
        for (int i = 0; i < result.Pages.Count; i++)
        {
            string Path(string path) => path.StartsWith("root.in.") || path.StartsWith("root.out.")
                ? $"{path}[{i}]" : $"root.room[{i}].{path[5..]}";
            blocks.AddRange(result.Pages[i].Blocks.Select(b => new Block(Path(b.Path), b.NativeType)));
            wires.AddRange(result.Pages[i].Wires.Select(w => new Wire(Path(w.From), Path(w.To))));
        }
        return new(result.Project, new(blocks, wires, []));
    }
}
