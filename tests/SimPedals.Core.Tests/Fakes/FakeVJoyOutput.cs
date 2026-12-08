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

    public ConcurrentQueue<(VJoyTarget Target, double Output)> SetAxisCalls { get; } = new();
    public ConcurrentQueue<uint> AcquireCalls { get; } = new();
    public ConcurrentQueue<uint> RelinquishCalls { get; } = new();

    public bool Acquire(uint deviceId)
    {
        AcquireCalls.Enqueue(deviceId);
        return !FailAcquire.Contains(deviceId);
    }

    public void SetAxis(VJoyTarget target, double output) => SetAxisCalls.Enqueue((target, output));

    public void Relinquish(uint deviceId) => RelinquishCalls.Enqueue(deviceId);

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
    }
}
