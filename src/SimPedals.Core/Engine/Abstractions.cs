using SimPedals.Core.Model;

namespace SimPedals.Core.Engine;

/// <summary>
/// Physical HID input: connected devices, hot-plug events and raw axis values.
/// Event contract: events are never raised while holding a lock that <see cref="GetRaw"/> (or
/// <see cref="Devices"/>) takes; for a device, <see cref="DeviceConnected"/> is raised before any of its
/// <see cref="Sample"/> events and <see cref="DeviceDisconnected"/> after its last one.
/// </summary>
public interface IHidInput : IDisposable
{
    /// <summary>Currently connected devices.</summary>
    IReadOnlyList<DeviceInfo> Devices { get; }

    /// <summary>A device was connected (also raised when a known device reconnects).</summary>
    event Action<DeviceInfo>? DeviceConnected;

    /// <summary>A device was disconnected; the argument is the device key.</summary>
    event Action<string>? DeviceDisconnected;

    /// <summary>Raised on any axis value change, from reader threads.</summary>
    event Action<AxisSample>? Sample;

    /// <summary>Latest raw value of an axis, or null if none has been read yet.</summary>
    int? GetRaw(string deviceKey, string axisKey);

    void Start();
}

/// <summary>
/// vJoy feeder. Implementations should report failures through return values and not throw;
/// <see cref="OutputEngine"/> nevertheless tolerates exceptions from every member (best effort, reported via its Error event).
/// </summary>
public interface IVJoyOutput
{
    bool IsAvailable { get; }

    bool Acquire(uint deviceId);

    /// <summary>
    /// Writes an output in [0,1]; the implementation scales it via <c>AxisTransform.ToVJoy</c>.
    /// Returns true if the driver accepted the value, false if it rejected it (or vJoy is unavailable).
    /// </summary>
    bool SetAxis(VJoyTarget target, double output);

    void Relinquish(uint deviceId);
}

/// <summary>Hides physical devices from games (HidHide). Changes may prompt UAC.</summary>
public interface IDeviceHider
{
    bool IsAvailable { get; }

    /// <summary>
    /// Makes <paramref name="desired"/> the set of device instance ids hidden by SimPedals: ids in
    /// <paramref name="previouslyHidden"/> that are not desired are unhidden, desired ids are hidden. Every change also
    /// registers the running SimPedals.exe on HidHide's allow-list. When both sets are equal nothing runs
    /// (<see cref="HideResult.Unchanged"/>) unless <paramref name="forceRegister"/> is set: then only the registration
    /// runs (used when the exe was moved since it was last registered).
    /// </summary>
    HideResult ApplyHiddenSet(IReadOnlyCollection<string> previouslyHidden, IReadOnlyCollection<string> desired, bool forceRegister);

    /// <summary>Unhides every device instance id that SimPedals hid.</summary>
    HideResult UnhideAll(IReadOnlyCollection<string> hiddenByUs);
}

public enum HideResult { Applied, Unchanged, Declined, Failed, NotInstalled }
