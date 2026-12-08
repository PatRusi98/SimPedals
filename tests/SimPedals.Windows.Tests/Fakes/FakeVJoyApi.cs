using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.Tests.Fakes;

/// <summary>Scriptable stand-in for vJoyInterface.dll; records the calls that change driver state.</summary>
internal sealed class FakeVJoyApi : IVJoyApi
{
    public bool IsEnabled { get; set; } = true;
    public short RawVersion { get; set; } = 0x219;

    /// <summary>Status per device id; unknown ids are <see cref="VjdStatus.Free"/>.</summary>
    public Dictionary<uint, VjdStatus> Statuses { get; } = [];

    public bool AcquireResult { get; set; } = true;
    public bool SetAxisResult { get; set; } = true;

    /// <summary>(device id, HID usage) pairs that exist; null means every axis exists.</summary>
    public HashSet<(uint DeviceId, uint Axis)>? ExistingAxes { get; set; }

    /// <summary>Ranges reported by GetVJDAxisMin/Max; a missing entry means the lookup fails.</summary>
    public Dictionary<(uint DeviceId, uint Axis), (int Min, int Max)> Ranges { get; } = [];

    /// <summary>Every member throws (simulates a broken native layer).</summary>
    public bool ThrowEverywhere { get; set; }

    public List<uint> AcquireCalls { get; } = [];
    public List<uint> RelinquishCalls { get; } = [];
    public List<(int Value, uint DeviceId, uint Axis)> SetAxisCalls { get; } = [];
    public int AxisExistsCalls { get; private set; }
    public int RangeCalls { get; private set; }

    public bool Enabled() => Check(IsEnabled);

    public short Version() => Check(RawVersion);

    public VjdStatus Status(uint deviceId) => Check(Statuses.GetValueOrDefault(deviceId, VjdStatus.Free));

    public bool Acquire(uint deviceId)
    {
        Check(0);
        AcquireCalls.Add(deviceId);
        return AcquireResult;
    }

    public void Relinquish(uint deviceId)
    {
        Check(0);
        RelinquishCalls.Add(deviceId);
    }

    public bool SetAxis(int value, uint deviceId, uint axis)
    {
        Check(0);
        SetAxisCalls.Add((value, deviceId, axis));
        return SetAxisResult;
    }

    public bool AxisExists(uint deviceId, uint axis)
    {
        Check(0);
        AxisExistsCalls++;
        return ExistingAxes is null || ExistingAxes.Contains((deviceId, axis));
    }

    public bool TryGetAxisRange(uint deviceId, uint axis, out int min, out int max)
    {
        Check(0);
        RangeCalls++;
        bool found = Ranges.TryGetValue((deviceId, axis), out var range);
        (min, max) = range;
        return found;
    }

    private T Check<T>(T value) =>
        ThrowEverywhere ? throw new InvalidOperationException("native layer failed") : value;
}
