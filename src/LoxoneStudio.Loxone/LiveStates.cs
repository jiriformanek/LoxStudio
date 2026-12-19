using System.Buffers.Binary;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace LoxoneStudio.Loxone;

internal sealed record LiveState(Guid Id, string Name, Guid? Control = null, string? Key = null,
    string? Action = null, string? Type = null)
{
    internal string Uuid => Id.ToString("D").Remove(23, 1);
}

internal readonly record struct LiveValue(double? Number, string? Text = null)
{
    internal string Display => Text ?? Number?.ToString("G6", CultureInfo.CurrentCulture) ?? "—";
    internal bool Active => Number is not (null or 0);
}

// Only scalar hardware I/O queries; the target and command are never supplied
// as free-form text. The response can omit /state or /astate.
internal readonly record struct LiveIoQuery(Guid Id, bool Input)
{
    internal string Command => "jdev/sps/io/" + Id.ToString("D").Remove(23, 1) + (Input ? "/state" : "/astate");

    internal static bool TryReply(JsonElement reply, out Guid id, out LiveValue value, out bool accepted)
    {
        id = default;
        value = new(null);
        accepted = false;
        if (!reply.TryGetProperty("control", out var control) || control.ValueKind != JsonValueKind.String) return false;
        var path = control.GetString()!.Split('/');
        if (path.Length < 4 || path[1] != "sps" || path[2] != "io" || !LiveStates.TryId(path[3], out id)) return false;
        accepted = LiveConnection.ResponseCode(reply) == 200;
        if (accepted && reply.TryGetProperty("value", out var field) &&
            double.TryParse(field.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
            value = new(number);
        return true;
    }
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
        using var doc = ReadStructure(data);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("LL", out var reply))
        {
            int code = LiveConnection.ResponseCode(reply);
            if (code != 200)
                throw new InvalidDataException($"Signed in, but the Miniserver refused LoxAPP3.json (code {code}). Check the user's visualization access in Config.");
            if (!reply.TryGetProperty("value", out root) || root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Signed in, but the Miniserver returned a command acknowledgement instead of LoxAPP3.json.");
        }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("msInfo", out var info) ||
            info.ValueKind != JsonValueKind.Object || !info.TryGetProperty("serialNr", out var number))
            throw new InvalidDataException($"Live could not verify project {serial}. LoxAPP3.json is missing msInfo.serialNr.");
        if (number.ValueKind != JsonValueKind.String || !PhysicalAddress.TryParse(number.GetString()!.Trim(), out var address) ||
            address.GetAddressBytes().Length != 6 || address.ToString() == "000000000000")
            throw new InvalidDataException($"Live could not verify project {serial}. LoxAPP3.json returned an invalid msInfo.serialNr.");
        if (!serial.Equals(address.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Live stopped. The Miniserver reports {address}, but the loaded project expects {serial}. Check the host and project.");
        if (!root.TryGetProperty("controls", out var controls) || controls.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The serial matches, but LoxAPP3.json has no controls list. Check visualization access in Config.");
        var rooms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("rooms", out var list))
            foreach (var room in list.EnumerateObject())
                rooms[room.Name] = Name(room.Value, room.Name);
        var states = new Dictionary<Guid, LiveState>();
        Visit(controls, "");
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
                string? actionPath = control.TryGetProperty("uuidAction", out var action) && action.ValueKind == JsonValueKind.String
                    ? action.GetString() : null;
                Guid? owner = TryId(actionPath, out var uuid) ? uuid : null;
                string? kind = control.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;
                if (control.TryGetProperty("states", out var entries) && entries.ValueKind == JsonValueKind.Object)
                {
                    foreach (var state in entries.EnumerateObject())
                    {
                        void Add(JsonElement item, string key)
                        {
                            if (item.ValueKind == JsonValueKind.String && TryId(item.GetString(), out var id))
                                states.TryAdd(id, new(id, $"{label} · {key}", owner, key, actionPath, kind));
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

    private static JsonDocument ReadStructure(byte[] data)
    {
        int offset = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        try { return JsonDocument.Parse(data.AsMemory(offset)); }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Signed in, but the Miniserver did not return valid JSON for LoxAPP3.json.", ex);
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
