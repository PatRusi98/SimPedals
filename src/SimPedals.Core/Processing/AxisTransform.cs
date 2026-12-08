using SimPedals.Core.Settings;

namespace SimPedals.Core.Processing;

/// <summary>Pure axis pipeline: raw value to normalised [0,1] (with inversion), response curve, and vJoy scaling.</summary>
public static class AxisTransform
{
    /// <summary>
    /// Maps <paramref name="raw"/> linearly from [<paramref name="rawMin"/>, <paramref name="rawMax"/>] to [0,1],
    /// clamped. If rawMin > rawMax the axis is inverted. If they are equal the result is 0.
    /// Arithmetic is done in double so the span cannot overflow for any int inputs.
    /// </summary>
    public static double Normalize(int raw, int rawMin, int rawMax)
    {
        if (rawMin == rawMax) return 0;
        double span = (double)rawMax - rawMin;
        double t = ((double)raw - rawMin) / span;
        return Math.Clamp(t, 0, 1);
    }

    /// <summary>Normalizes the raw value using the tuning's range, then evaluates its response curve.</summary>
    public static double Apply(int raw, AxisTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        return tuning.Curve.Evaluate(Normalize(raw, tuning.RawMin, tuning.RawMax));
    }

    /// <summary>
    /// Scales a normalised output to the vJoy range and rounds half away from zero.
    /// The output is clamped to [0,1] first; NaN is treated as 0. The result is always within [vjoyMin, vjoyMax].
    /// </summary>
    public static int ToVJoy(double output, int vjoyMin, int vjoyMax)
    {
        double t = double.IsNaN(output) ? 0 : Math.Clamp(output, 0, 1);
        double scaled = vjoyMin + t * ((double)vjoyMax - vjoyMin);
        double rounded = Math.Round(scaled, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(rounded, Math.Min(vjoyMin, vjoyMax), Math.Max(vjoyMin, vjoyMax));
    }
}
