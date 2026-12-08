using System.Runtime.InteropServices;

namespace SimPedals.Windows.VJoy;

/// <summary>vJoy device status (<c>enum VjdStat</c> of the vJoy SDK).</summary>
internal enum VjdStatus
{
    /// <summary>Owned by this process.</summary>
    Own = 0,
    /// <summary>Exists and is not owned by anyone.</summary>
    Free = 1,
    /// <summary>Owned by another process.</summary>
    Busy = 2,
    /// <summary>Not configured or the driver is down.</summary>
    Missing = 3,
    Unknown = 4,
}

/// <summary>
/// The vJoyInterface.dll functions SimPedals uses, with the SDK's types mapped to .NET (BOOL → bool, LONG → int).
/// Axis ids are HID usages (X = 0x30 … Sl1 = 0x37). Seam so <see cref="VJoyOutput"/> can be tested without the driver.
/// </summary>
internal interface IVJoyApi
{
    /// <summary><c>vJoyEnabled</c>: the driver is installed and enabled.</summary>
    bool Enabled();

    /// <summary><c>GetvJoyVersion</c>: e.g. 0x219 for 2.1.9; 0 if unknown.</summary>
    short Version();

    /// <summary><c>GetVJDStatus</c>.</summary>
    VjdStatus Status(uint deviceId);

    /// <summary><c>AcquireVJD</c>.</summary>
    bool Acquire(uint deviceId);

    /// <summary><c>RelinquishVJD</c>.</summary>
    void Relinquish(uint deviceId);

    /// <summary><c>SetAxis</c>; the device must be acquired by this process.</summary>
    bool SetAxis(int value, uint deviceId, uint axis);

    /// <summary><c>GetVJDAxisExist</c>.</summary>
    bool AxisExists(uint deviceId, uint axis);

    /// <summary><c>GetVJDAxisMin</c> and <c>GetVJDAxisMax</c>; false if either is unavailable or fails.</summary>
    bool TryGetAxisRange(uint deviceId, uint axis, out int min, out int max);
}

/// <summary>
/// <see cref="IVJoyApi"/> over vJoyInterface.dll, loaded at run time with <see cref="NativeLibrary"/> (vJoy is an
/// optional dependency, so the DLL cannot be a static import) and called through <c>__cdecl</c> function pointers.
/// </summary>
/// <remarks>
/// <para>Required exports: <c>vJoyEnabled</c>, <c>GetVJDStatus</c>, <c>AcquireVJD</c>, <c>RelinquishVJD</c>,
/// <c>SetAxis</c>; without any of them loading fails. Optional exports and their fallbacks when a (older) DLL
/// lacks them: <c>GetvJoyVersion</c> → 0 (unknown); <c>GetVJDAxisExist</c> → every axis is assumed to exist
/// (<c>SetAxis</c> then reports a missing one by failing); <c>GetVJDAxisMin</c>/<c>GetVJDAxisMax</c> → no range, so
/// <see cref="VJoyOutput"/> uses its documented fallback range.</para>
/// <para>The library stays loaded for the life of the process.</para>
/// </remarks>
internal sealed unsafe class VJoyNative : IVJoyApi
{
    private static readonly string[] RequiredExports = ["vJoyEnabled", "GetVJDStatus", "AcquireVJD", "RelinquishVJD", "SetAxis"];

    private readonly delegate* unmanaged[Cdecl]<int> _vJoyEnabled;
    private readonly delegate* unmanaged[Cdecl]<short> _getvJoyVersion;
    private readonly delegate* unmanaged[Cdecl]<uint, int> _getVJDStatus;
    private readonly delegate* unmanaged[Cdecl]<uint, int> _acquireVJD;
    private readonly delegate* unmanaged[Cdecl]<uint, void> _relinquishVJD;
    private readonly delegate* unmanaged[Cdecl]<int, uint, uint, int> _setAxis;
    private readonly delegate* unmanaged[Cdecl]<uint, uint, int> _getVJDAxisExist;
    private readonly delegate* unmanaged[Cdecl]<uint, uint, int*, int> _getVJDAxisMin;
    private readonly delegate* unmanaged[Cdecl]<uint, uint, int*, int> _getVJDAxisMax;

    private VJoyNative(nint library)
    {
        _vJoyEnabled = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(library, "vJoyEnabled");
        _getVJDStatus = (delegate* unmanaged[Cdecl]<uint, int>)NativeLibrary.GetExport(library, "GetVJDStatus");
        _acquireVJD = (delegate* unmanaged[Cdecl]<uint, int>)NativeLibrary.GetExport(library, "AcquireVJD");
        _relinquishVJD = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(library, "RelinquishVJD");
        _setAxis = (delegate* unmanaged[Cdecl]<int, uint, uint, int>)NativeLibrary.GetExport(library, "SetAxis");
        _getvJoyVersion = (delegate* unmanaged[Cdecl]<short>)Optional(library, "GetvJoyVersion");
        _getVJDAxisExist = (delegate* unmanaged[Cdecl]<uint, uint, int>)Optional(library, "GetVJDAxisExist");
        _getVJDAxisMin = (delegate* unmanaged[Cdecl]<uint, uint, int*, int>)Optional(library, "GetVJDAxisMin");
        _getVJDAxisMax = (delegate* unmanaged[Cdecl]<uint, uint, int*, int>)Optional(library, "GetVJDAxisMax");
    }

    /// <summary>Loads the DLL at <paramref name="dllPath"/>; null (with a reason in <paramref name="error"/>) on failure.</summary>
    public static VJoyNative? TryLoad(string dllPath, out string? error)
    {
        nint library;
        try
        {
            library = NativeLibrary.Load(dllPath);
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or ArgumentException)
        {
            error = $"Could not load {dllPath}: {e.Message}";
            return null;
        }

        var missing = RequiredExports.Where(name => !NativeLibrary.TryGetExport(library, name, out _)).ToList();
        if (missing.Count > 0)
        {
            NativeLibrary.Free(library);
            error = $"{dllPath} is not a usable vJoyInterface.dll (missing {string.Join(", ", missing)}).";
            return null;
        }

        error = null;
        return new VJoyNative(library);
    }

    public bool Enabled() => _vJoyEnabled() != 0;

    public short Version() => _getvJoyVersion is null ? (short)0 : _getvJoyVersion();

    public VjdStatus Status(uint deviceId) => (VjdStatus)_getVJDStatus(deviceId);

    public bool Acquire(uint deviceId) => _acquireVJD(deviceId) != 0;

    public void Relinquish(uint deviceId) => _relinquishVJD(deviceId);

    public bool SetAxis(int value, uint deviceId, uint axis) => _setAxis(value, deviceId, axis) != 0;

    public bool AxisExists(uint deviceId, uint axis) => _getVJDAxisExist is null || _getVJDAxisExist(deviceId, axis) != 0;

    public bool TryGetAxisRange(uint deviceId, uint axis, out int min, out int max)
    {
        int lo = 0, hi = 0;
        bool ok = _getVJDAxisMin is not null && _getVJDAxisMax is not null
            && _getVJDAxisMin(deviceId, axis, &lo) != 0
            && _getVJDAxisMax(deviceId, axis, &hi) != 0;
        (min, max) = ok ? (lo, hi) : (0, 0);
        return ok;
    }

    private static nint Optional(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out var address) ? address : 0;
}
