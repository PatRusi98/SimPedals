namespace SimPedals.Core.Model;

/// <summary>Raw identity of a connected HID device, as reported by the HID layer.</summary>
public sealed record RawDeviceId(ushort Vid, ushort Pid, string? Serial, string LocationPath);

/// <summary>Derives stable, persistable device keys from raw device identities.</summary>
public static class DeviceIdentity
{
    /// <summary>
    /// Returns one key per input device, in input order. A device is keyed by its serial
    /// (<c>VID_xxxx&amp;PID_xxxx&amp;SN_serial</c>) when the trimmed serial is non-empty and unique among
    /// connected devices with the same VID/PID; otherwise by location (<c>...&amp;LOC_path</c>).
    /// Keys are always distinct: later duplicates get <c>#2</c>, <c>#3</c>, ... appended.
    /// </summary>
    public static IReadOnlyList<string> AssignKeys(IReadOnlyList<RawDeviceId> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);

        var serials = new string?[devices.Count];
        var serialCounts = new Dictionary<(ushort Vid, ushort Pid, string Serial), int>();
        for (int i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            var serial = device.Serial?.Trim();
            if (string.IsNullOrEmpty(serial)) continue;

            serials[i] = serial;
            var id = (device.Vid, device.Pid, serial);
            serialCounts[id] = serialCounts.GetValueOrDefault(id) + 1;
        }

        var keys = new List<string>(devices.Count);
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            var prefix = $"VID_{device.Vid:X4}&PID_{device.Pid:X4}";
            var serial = serials[i];
            var key = serial is not null && serialCounts[(device.Vid, device.Pid, serial)] == 1
                ? $"{prefix}&SN_{serial}"
                : $"{prefix}&LOC_{device.LocationPath}";
            keys.Add(MakeUnique(key, used));
        }
        return keys;
    }

    private static string MakeUnique(string key, HashSet<string> used)
    {
        var candidate = key;
        for (int n = 2; !used.Add(candidate); n++)
        {
            candidate = $"{key}#{n}";
        }
        return candidate;
    }
}
