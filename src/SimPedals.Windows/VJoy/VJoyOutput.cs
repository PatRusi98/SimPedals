using System.Collections.Concurrent;
using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;

namespace SimPedals.Windows.VJoy;

/// <summary>Loads the vJoy API from a DLL path; null (with a reason) on failure.</summary>
internal delegate IVJoyApi? VJoyApiLoader(string dllPath, out string? error);

/// <summary>
/// <see cref="IVJoyOutput"/> over vJoyInterface.dll. No member throws: failures are reported through return values
/// (<see cref="Acquire"/>, <see cref="SetAxis"/> / <see cref="TrySetAxis"/>, <see cref="AxisExists"/>) or only traced
/// (<see cref="Relinquish"/>), and unexpected exceptions from the native layer are traced and treated as failures.
/// A write the driver rejects is traced once per failure streak of a target (not at sample rate).
/// </summary>
/// <remarks>
/// <para>The vJoy axis id is <see cref="VJoyTarget.HidUsage"/>. Outputs are scaled with
/// <see cref="AxisTransform.ToVJoy"/> to the range the driver reports for the axis (<c>GetVJDAxisMin/Max</c>); if
/// that is not available, to <see cref="FallbackAxisMin"/>..<see cref="FallbackAxisMax"/> (one LSB under vJoy 2.x's
/// documented maximum 0x8000, so a full output can never be out of range or clamped).</para>
/// <para>Axis ranges and existence are cached per target; call <see cref="ResetCache"/> after vJoy was reconfigured
/// (e.g. after <see cref="VJoyConfigurator.EnsureAxesAsync(uint, IEnumerable{VJoyAxis})"/>). A failed range lookup
/// is not cached. Members are thread-safe.</para>
/// </remarks>
public sealed class VJoyOutput : IVJoyOutput
{
    /// <summary>Axis minimum used when the driver cannot report one.</summary>
    public const int FallbackAxisMin = 0;

    /// <summary>
    /// Axis maximum used when the driver cannot report one: 0x7FFF. vJoy 2.x documents 0x8000; undershooting by one
    /// LSB is safer than a write the driver might reject or clamp (ruling R26).
    /// </summary>
    public const int FallbackAxisMax = 0x7FFF;

    private readonly IVJoyApi _api;
    private readonly ConcurrentDictionary<VJoyTarget, bool> _axisExists = new();
    private readonly ConcurrentDictionary<VJoyTarget, (int Min, int Max)> _ranges = new();
    private readonly ConcurrentDictionary<VJoyTarget, byte> _rejecting = new();

    internal VJoyOutput(IVJoyApi api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        DriverVersion = DecodeVersion(Guarded(_api.Version, (short)0));
    }

    /// <summary>Version reported by the vJoy driver, or null if unknown.</summary>
    public Version? DriverVersion { get; }

    /// <summary>vJoy is installed and its driver enabled (checked on every call).</summary>
    public bool IsAvailable => Guarded(_api.Enabled, false);

    /// <summary>
    /// Loads vJoyInterface.dll from the vJoy installation (see <see cref="VJoyInstallation"/>). Returns null with a
    /// reason in <paramref name="error"/> if vJoy is not installed or the DLL cannot be used. A loaded DLL with a
    /// disabled driver still yields an instance; see <see cref="IsAvailable"/>. Never throws.
    /// </summary>
    public static VJoyOutput? TryCreate(out string? error) =>
        TryCreate(() => VJoyInstallation.Find(VJoyInstallation.InterfaceDll), VJoyNative.TryLoad, out error);

    internal static VJoyOutput? TryCreate(Func<string?> findDll, VJoyApiLoader load, out string? error)
    {
        try
        {
            if (findDll() is not { } path)
            {
                error = $"vJoy is not installed (vJoyInterface.dll not found; looked in the vJoy install location and {VJoyInstallation.DefaultDirectory}).";
                return null;
            }
            if (load(path, out var loadError) is not { } api)
            {
                error = loadError ?? $"Could not load {path}.";
                return null;
            }
            error = null;
            return new VJoyOutput(api);
        }
        catch (Exception e)
        {
            error = $"Could not load vJoy: {e.Message}";
            return null;
        }
    }

    /// <summary>True if this process owns the device afterwards (already owned, or free and acquired now).</summary>
    public bool Acquire(uint deviceId) => Guarded(() => _api.Status(deviceId) switch
    {
        VjdStatus.Own => true,
        VjdStatus.Free => _api.Acquire(deviceId),
        _ => false,
    }, false);

    /// <summary>Same as <see cref="TrySetAxis"/>: true if the driver accepted the value.</summary>
    public bool SetAxis(VJoyTarget target, double output) => TrySetAxis(target, output);

    /// <summary>Writes the value; true if the driver accepted it (a rejection is traced once per failure streak).</summary>
    public bool TrySetAxis(VJoyTarget target, double output)
    {
        bool accepted;
        string? reason = null;
        try
        {
            var (min, max) = RangeOf(target);
            int value = AxisTransform.ToVJoy(output, min, max);
            accepted = _api.SetAxis(value, target.DeviceId, (uint)target.HidUsage);
            if (!accepted) reason = $"value {value}, range {min}..{max}";
        }
        catch (Exception e)
        {
            accepted = false;
            reason = e.Message;
        }

        if (accepted)
        {
            _rejecting.TryRemove(target, out _);
        }
        else if (_rejecting.TryAdd(target, 0))
        {
            Trace.WriteLine($"SimPedals: vJoy rejected SetAxis({target}): {reason}. Not traced again until a write succeeds.");
        }
        return accepted;
    }

    public void Relinquish(uint deviceId) => Guarded(() => { _api.Relinquish(deviceId); return true; }, false);

    /// <summary>The vJoy device has the axis (cached; false if it cannot be determined).</summary>
    public bool AxisExists(VJoyTarget target)
    {
        if (_axisExists.TryGetValue(target, out bool exists)) return exists;
        try
        {
            exists = _api.AxisExists(target.DeviceId, (uint)target.HidUsage);
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals: vJoy GetVJDAxisExist({target}) failed: {e.Message}");
            return false; // not cached: the failure may be transient
        }
        _axisExists[target] = exists;
        return exists;
    }

    /// <summary>Forgets cached axis existence and ranges (call after vJoy was reconfigured).</summary>
    public void ResetCache()
    {
        _axisExists.Clear();
        _ranges.Clear();
    }

    /// <summary>Decodes <c>GetvJoyVersion</c> (one nibble each for major, minor, build: 0x219 → 2.1.9); 0 → null.</summary>
    internal static Version? DecodeVersion(short raw) =>
        raw == 0 ? null : new Version((raw >> 8) & 0xF, (raw >> 4) & 0xF, raw & 0xF);

    private (int Min, int Max) RangeOf(VJoyTarget target)
    {
        if (_ranges.TryGetValue(target, out var range)) return range;
        if (!_api.TryGetAxisRange(target.DeviceId, (uint)target.HidUsage, out int min, out int max))
        {
            return (FallbackAxisMin, FallbackAxisMax);
        }
        return _ranges[target] = (min, max);
    }

    private static T Guarded<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals: vJoy call failed: {e.Message}");
            return fallback;
        }
    }
}
