using System.Collections.Concurrent;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;

namespace SimPedals.Core.Tests.Fakes;

/// <summary>Records every vJoy call in order.</summary>
public sealed class FakeVJoyOutput : IVJoyOutput
{
    public bool IsAvailable { get; set; } = true;

    /// <summary>Device ids for which <see cref="Acquire"/> fails.</summary>
    public HashSet<uint> FailAcquire { get; } = [];

    /// <summary>Targets for which <see cref="SetAxis"/> throws (the call is not recorded).</summary>
    public HashSet<VJoyTarget> ThrowOnSetAxis { get; } = [];

    /// <summary>Targets for which <see cref="SetAxis"/> returns false like a rejecting driver (the call is still recorded).</summary>
    public HashSet<VJoyTarget> RejectSetAxis { get; } = [];

    /// <summary>Device ids for which <see cref="Relinquish"/> throws (the call is still recorded).</summary>
    public HashSet<uint> ThrowOnRelinquish { get; } = [];

    public ConcurrentQueue<(VJoyTarget Target, double Output)> SetAxisCalls { get; } = new();
    public ConcurrentQueue<uint> AcquireCalls { get; } = new();
    public ConcurrentQueue<uint> RelinquishCalls { get; } = new();

    /// <summary>SetAxis (Target set) and Relinquish (DeviceId set) calls in call order.</summary>
    public ConcurrentQueue<(VJoyTarget? Target, double Output, uint? Relinquished)> Log { get; } = new();

    public bool Acquire(uint deviceId)
    {
        AcquireCalls.Enqueue(deviceId);
        return !FailAcquire.Contains(deviceId);
    }

    public bool SetAxis(VJoyTarget target, double output)
    {
        if (ThrowOnSetAxis.Contains(target)) throw new InvalidOperationException($"SetAxis failed for {target}.");
        SetAxisCalls.Enqueue((target, output));
        Log.Enqueue((target, output, null));
        return !RejectSetAxis.Contains(target);
    }

    public void Relinquish(uint deviceId)
    {
        RelinquishCalls.Enqueue(deviceId);
        Log.Enqueue((null, 0, deviceId));
        if (ThrowOnRelinquish.Contains(deviceId)) throw new InvalidOperationException($"Relinquish failed for {deviceId}.");
    }

    /// <summary>Last value written to <paramref name="target"/>, or null if never written.</summary>
    public double? Last(VJoyTarget target)
    {
        double? last = null;
        foreach (var (t, v) in SetAxisCalls)
        {
            if (t == target) last = v;
        }
        return last;
    }

    public IReadOnlyList<double> ValuesOf(VJoyTarget target) =>
        [.. SetAxisCalls.Where(c => c.Target == target).Select(c => c.Output)];

    public void Clear()
    {
        SetAxisCalls.Clear();
        AcquireCalls.Clear();
        RelinquishCalls.Clear();
        Log.Clear();
    }
}
