using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LoxoneStudio.Loxone;

internal sealed record LiveState(Guid Id, string Name)
{
    internal string Uuid => Id.ToString("D").Remove(23, 1);
}

internal readonly record struct LiveValue(double? Number, string? Text = null)
{
    internal string Display => Text ?? Number?.ToString("G6", CultureInfo.CurrentCulture) ?? "—";
    internal bool Active => Number is not (null or 0);
}

internal static class LiveStates
{
    internal static bool TryId(string? value, out Guid id)
    {
        id = default;
        if (value is not { Length: 35 or 36 }) return false;
        return Guid.TryParseExact(value.Length == 35 ? value.Insert(23, "-") : value, "D", out id)
            && id != Guid.Empty;
    }

    internal static LiveState[] Catalog(byte[] data, string serial)
    {
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        if (!root.TryGetProperty("msInfo", out var info) || !info.TryGetProperty("serialNr", out var number) ||
            !serial.Equals(number.GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This Miniserver does not match the loaded project's serial number.");
        var rooms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("rooms", out var list))
            foreach (var room in list.EnumerateObject())
                rooms[room.Name] = Name(room.Value, room.Name);
        var states = new Dictionary<Guid, LiveState>();
        Visit(root.GetProperty("controls"), "");
        return states.Values.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        static string Name(JsonElement item, string fallback) =>
            item.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } text ? text : fallback;

        void Visit(JsonElement controls, string parent)
        {
            foreach (var property in controls.EnumerateObject())
            {
                var control = property.Value;
                string prefix = parent;
                if (prefix == "" && control.TryGetProperty("room", out var room) &&
                    rooms.TryGetValue(room.GetString() ?? "", out var title)) prefix = title + " / ";
                string label = prefix + Name(control, property.Name);
                if (control.TryGetProperty("states", out var entries) && entries.ValueKind == JsonValueKind.Object)
                {
                    foreach (var state in entries.EnumerateObject())
                    {
                        void Add(JsonElement item, string key)
                        {
                            if (item.ValueKind == JsonValueKind.String && TryId(item.GetString(), out var id))
                                states.TryAdd(id, new(id, $"{label} · {key}"));
                        }
                        if (state.Value.ValueKind == JsonValueKind.Array)
                        {
                            int index = 0;
                            foreach (var item in state.Value.EnumerateArray()) Add(item, $"{state.Name}[{index++}]");
                        }
                        else Add(state.Value, state.Name);
                    }
                }
                if (control.TryGetProperty("subControls", out var children) && children.ValueKind == JsonValueKind.Object)
                    Visit(children, label + " / ");
            }
        }
    }

    internal static Dictionary<Guid, LiveValue> Decode(int kind, ReadOnlySpan<byte> table)
    {
        var result = new Dictionary<Guid, LiveValue>();
        while (!table.IsEmpty)
        {
            if (kind == 2 && table.Length >= 24)
            {
                var value = BinaryPrimitives.ReadDoubleLittleEndian(table[16..]);
                result[new Guid(table[..16])] = new(double.IsFinite(value) ? value : null);
                table = table[24..];
            }
            else if (kind == 3 && table.Length >= 36)
            {
                int count = BinaryPrimitives.ReadInt32LittleEndian(table[32..]);
                if (count < 0 || count > table.Length - 36 || ((count + 3) & ~3) > table.Length - 36)
                    throw new InvalidDataException("Invalid live text length.");
                string text = Encoding.UTF8.GetString(table.Slice(36, count)).TrimEnd('\0');
                result[new Guid(table[..16])] = new(null, text);
                table = table[(36 + ((count + 3) & ~3))..];
            }
            else throw new InvalidDataException("Incomplete live state record.");
        }
        return result;
    }
}
