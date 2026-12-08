using System.Collections.Immutable;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;

namespace SimPedals.Core.Settings;

/// <summary>Per-axis tuning: the raw input range (min > max inverts the axis) and the response curve.</summary>
public sealed record AxisTuning(int RawMin, int RawMax, ResponseCurve Curve);

/// <summary>Tuning and vJoy target of one physical axis inside a profile.</summary>
public sealed record AxisProfileEntry(AxisTuning Tuning, VJoyTarget? Target);

/// <summary>A named set of per-axis settings. Axes are keyed by <c>"{deviceKey}|{axisKey}"</c>.</summary>
public sealed record Profile(Guid Id, string Name, ImmutableDictionary<string, AxisProfileEntry> Axes)
{
    /// <summary>File format version; files with a higher version are treated as corrupt.</summary>
    public int SchemaVersion { get; init; } = 1;

    public static string AxisKey(string deviceKey, string axisKey) => $"{deviceKey}|{axisKey}";
}
