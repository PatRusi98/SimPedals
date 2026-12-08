using System.Collections.Immutable;

namespace SimPedals.Core.Settings;

/// <summary>User-visible name and visibility of one axis of a device.</summary>
public sealed record AxisSettings(string? Name, bool Hidden);

/// <summary>A user-defined group of devices.</summary>
public sealed record DeviceGroup(Guid Id, string Name);

/// <summary>Per-device settings. <paramref name="LastInstanceId"/> is the last seen HID instance id (null until seen).</summary>
public sealed record DeviceSettings(
    string? Name,
    bool UseInGames,
    ImmutableDictionary<string, AxisSettings> Axes,
    Guid? GroupId,
    string? LastInstanceId);

/// <summary>Settings shared by all profiles (global.json).</summary>
public sealed record GlobalSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public Guid DefaultProfileId { get; init; }
    public ImmutableDictionary<string, DeviceSettings> Devices { get; init; } = ImmutableDictionary<string, DeviceSettings>.Empty;
    public ImmutableList<DeviceGroup> Groups { get; init; } = ImmutableList<DeviceGroup>.Empty;

    /// <summary>Device instance ids that SimPedals itself hid via HidHide.</summary>
    public ImmutableList<string> HiddenByUs { get; init; } = ImmutableList<string>.Empty;

    /// <summary>
    /// Full path of the SimPedals.exe last registered on HidHide's allow-list (null if none yet). When the running exe
    /// has another path and devices are hidden, the next Save registers it again.
    /// </summary>
    public string? RegisteredAppPath { get; init; }
}
