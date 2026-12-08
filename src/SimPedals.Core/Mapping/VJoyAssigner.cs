using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Mapping;

/// <summary>
/// Assigns vJoy targets to the axes of devices that are used in games (pure logic, no I/O).
/// </summary>
public static class VJoyAssigner
{
    private static readonly int AxesPerVJoyDevice = Enum.GetValues<VJoyAxis>().Length;

    /// <summary>
    /// Returns a copy of <paramref name="profile"/> where every non-hidden axis of every connected device with
    /// "Use in games" on has a vJoy target. Existing targets are kept; free slots are filled in order
    /// (vJoy device 1 X..Sl1, then device 2, ...). Targets of axes that are not fed are cleared.
    /// Entries of devices that are not connected are left untouched and their targets stay reserved.
    /// </summary>
    public static Profile AssignMissing(Profile profile, GlobalSettings global, IReadOnlyList<DeviceInfo> connected)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(connected);

        var axes = profile.Axes.ToBuilder();
        var sortedKeys = profile.Axes.Keys.Order(StringComparer.Ordinal).ToList();
        var claimed = new HashSet<VJoyTarget>();

        // Targets of entries that belong to disconnected devices are reserved and never changed.
        foreach (var key in sortedKeys)
        {
            if (OwnerOf(connected, key) is null && axes[key].Target is { } reserved)
            {
                claimed.Add(reserved);
            }
        }

        // Connected entries: clear targets of axes that are not fed, then drop duplicate claims
        // (the first in ordinal key order keeps its target).
        foreach (var key in sortedKeys)
        {
            if (OwnerOf(connected, key) is not { } owner)
            {
                continue;
            }

            var axisKey = key[(owner.Key.Length + 1)..];
            var entry = axes[key];
            if (entry.Target is not { } target)
            {
                continue;
            }

            if (!IsFed(global, owner.Key, axisKey) || !claimed.Add(target))
            {
                axes[key] = entry with { Target = null };
            }
        }

        // Fill free slots for fed axes, in connected-device and axis order.
        var fed = new List<(string Key, AxisInfo Axis)>();
        foreach (var device in connected)
        {
            foreach (var axis in device.Axes)
            {
                if (IsFed(global, device.Key, axis.Key))
                {
                    fed.Add((Profile.AxisKey(device.Key, axis.Key), axis));
                }
            }
        }

        int nextSlot = 0;
        foreach (var (key, axis) in fed)
        {
            if (axes.TryGetValue(key, out var existing) && existing.Target is not null)
            {
                continue;
            }

            var target = SlotAt(nextSlot++);
            while (claimed.Contains(target))
            {
                target = SlotAt(nextSlot++);
            }
            claimed.Add(target);

            axes[key] = existing is null
                ? new AxisProfileEntry(new AxisTuning(axis.LogicalMin, axis.LogicalMax, ResponseCurve.Linear), target)
                : existing with { Target = target };
        }

        return profile with { Axes = axes.ToImmutable() };
    }

    /// <summary>Highest vJoy device id used by any target in the profile, or 0 if none.</summary>
    public static int RequiredVJoyDevices(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        uint highest = 0;
        foreach (var entry in profile.Axes.Values)
        {
            if (entry.Target is { } target && target.DeviceId > highest)
            {
                highest = target.DeviceId;
            }
        }
        return (int)highest;
    }

    private static bool IsFed(GlobalSettings global, string deviceKey, string axisKey) =>
        global.Devices.TryGetValue(deviceKey, out var device)
        && device.UseInGames
        && !(device.Axes.TryGetValue(axisKey, out var axis) && axis.Hidden);

    private static DeviceInfo? OwnerOf(IReadOnlyList<DeviceInfo> connected, string profileKey)
    {
        foreach (var device in connected)
        {
            if (profileKey.StartsWith(device.Key + "|", StringComparison.Ordinal))
            {
                return device;
            }
        }
        return null;
    }

    private static VJoyTarget SlotAt(int index) =>
        new((uint)(index / AxesPerVJoyDevice) + 1, (VJoyAxis)(index % AxesPerVJoyDevice));
}
