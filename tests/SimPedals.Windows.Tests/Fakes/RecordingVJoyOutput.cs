using System.Collections.Concurrent;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;

namespace SimPedals.Windows.Tests.Fakes;

/// <summary>Records every <see cref="IVJoyOutput"/> call in order.</summary>
internal sealed class RecordingVJoyOutput : IVJoyOutput
{
    public bool Available { get; set; } = true;

    /// <summary>Device ids for which <see cref="Acquire"/> returns false.</summary>
    public HashSet<uint> FailAcquire { get; } = [];

    /// <summary>Targets for which <see cref="SetAxis"/> throws (the call is not recorded).</summary>
    public HashSet<VJoyTarget> ThrowOnSetAxis { get; } = [];

    /// <summary>Targets for which <see cref="SetAxis"/> returns false (the call is still recorded).</summary>
    public HashSet<VJoyTarget> RejectSetAxis { get; } = [];

    /// <summary>Every member throws.</summary>
    public bool ThrowEverywhere { get; set; }

    /// <summary>Calls in order, e.g. "Acquire 1", "SetAxis 1 X 0.1", "Relinquish 1".</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    public bool IsAvailable => ThrowEverywhere ? throw new InvalidOperationException("broken") : Available;

    public bool Acquire(uint deviceId)
    {
        Record($"Acquire {deviceId}");
        return !FailAcquire.Contains(deviceId);
    }

    public bool SetAxis(VJoyTarget target, double output)
    {
        if (ThrowOnSetAxis.Contains(target)) throw new InvalidOperationException($"SetAxis failed for {target}.");
        Record(FormattableString.Invariant($"SetAxis {target.DeviceId} {target.Axis} {output}"));
        return !RejectSetAxis.Contains(target);
    }

    public void Relinquish(uint deviceId) => Record($"Relinquish {deviceId}");

    private void Record(string call)
    {
        if (ThrowEverywhere) throw new InvalidOperationException("broken");
        Calls.Enqueue(call);
    }
}
