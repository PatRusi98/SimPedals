using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Tests;

public class AxisTransformTests
{
    [Fact] public void Normalize_MapsMinToZeroMaxToOne() { Assert.Equal(0, AxisTransform.Normalize(1700, 1700, 65535)); Assert.Equal(1, AxisTransform.Normalize(65535, 1700, 65535)); }
    [Fact] public void Normalize_ClampsOutsideRange() { Assert.Equal(0, AxisTransform.Normalize(400, 1700, 65535)); Assert.Equal(1, AxisTransform.Normalize(70000, 1700, 65535)); }
    [Fact] public void Normalize_MinGreaterThanMax_Inverts() { Assert.Equal(1, AxisTransform.Normalize(100, 1000, 100)); Assert.Equal(0, AxisTransform.Normalize(1000, 1000, 100)); Assert.Equal(0.5, AxisTransform.Normalize(550, 1000, 100), 6); }
    [Fact] public void Normalize_MinEqualsMax_ReturnsZero() { Assert.Equal(0, AxisTransform.Normalize(500, 500, 500)); Assert.Equal(0, AxisTransform.Normalize(900, 500, 500)); }
    [Fact] public void Normalize_SignedRange() => Assert.Equal(0.5, AxisTransform.Normalize(0, -32768, 32768), 6);
    [Fact] public void Apply_UsesCurve() => Assert.Equal(0.25, AxisTransform.Apply(500, new AxisTuning(0, 1000, ResponseCurve.Progressive)), 6);
    [Fact] public void ToVJoy_ScalesAndClamps() { Assert.Equal(1, AxisTransform.ToVJoy(0, 1, 32768)); Assert.Equal(32768, AxisTransform.ToVJoy(1, 1, 32768)); Assert.Equal(32768, AxisTransform.ToVJoy(1.7, 1, 32768)); Assert.Equal(16385, AxisTransform.ToVJoy(0.5, 1, 32768)); }

    [Fact]
    public void Normalize_ExtremeIntRange_StaysWithinUnitInterval()
    {
        Assert.Equal(0, AxisTransform.Normalize(int.MinValue, int.MinValue, int.MaxValue));
        Assert.Equal(1, AxisTransform.Normalize(int.MaxValue, int.MinValue, int.MaxValue));
        Assert.Equal(0.5, AxisTransform.Normalize(0, int.MinValue, int.MaxValue), 6);
        var inverted = AxisTransform.Normalize(0, int.MaxValue, int.MinValue);
        Assert.InRange(inverted, 0, 1);
    }

    [Fact]
    public void ToVJoy_NaN_TreatedAsZero()
    {
        Assert.Equal(1, AxisTransform.ToVJoy(double.NaN, 1, 32768));
    }

    [Fact]
    public void ToVJoy_RoundsHalfAwayFromZero()
    {
        Assert.Equal(3, AxisTransform.ToVJoy(0.25, 0, 10));
    }
}
