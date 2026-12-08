using SimPedals.Core.Processing;

namespace SimPedals.Core.Settings;

/// <summary>Per-axis tuning: the raw input range (min > max inverts the axis) and the response curve.</summary>
public sealed record AxisTuning(int RawMin, int RawMax, ResponseCurve Curve);
