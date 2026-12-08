using System.Windows;
using SimPedals.App.Controls;
using SimPedals.Core.Processing;

namespace SimPedals.App.Tests;

public sealed class CurveMappingTests
{
    private static readonly Rect Plot = new(10, 20, 200, 100); // left 10, top 20, right 210, bottom 120

    [Fact]
    public void PlotArea_IsInsetOnEverySide_AndNeverNegative()
    {
        Assert.Equal(new Rect(6, 6, 228, 138), CurveMapping.PlotArea(new Size(240, 150), 6));
        Assert.Equal(new Rect(6, 6, 0, 0), CurveMapping.PlotArea(new Size(4, 4), 6));
    }

    [Theory]
    [InlineData(0, 0, 10, 120)]
    [InlineData(1, 1, 210, 20)]
    [InlineData(0.25, 0.5, 60, 70)]
    [InlineData(1, 0, 210, 120)]
    public void ToPixel_PutsYUpwards(double x, double y, double px, double py)
    {
        var p = CurveMapping.ToPixel(new CurvePoint(x, y), Plot);

        Assert.Equal(px, p.X, 9);
        Assert.Equal(py, p.Y, 9);
    }

    [Fact]
    public void ToCurve_IsTheInverseOfToPixel()
    {
        var c = CurveMapping.ToCurve(new Point(60, 70), Plot);

        Assert.Equal(0.25, c.X, 9);
        Assert.Equal(0.5, c.Y, 9);
    }

    [Fact]
    public void ToCurve_ClampsPointsOutsideThePlotToTheUnitSquare()
    {
        Assert.Equal(new CurvePoint(0, 1), CurveMapping.ToCurve(new Point(-50, -50), Plot));
        Assert.Equal(new CurvePoint(1, 0), CurveMapping.ToCurve(new Point(500, 500), Plot));
    }

    [Fact]
    public void ToCurve_OnAnEmptyPlot_IsTheOrigin()
    {
        Assert.Equal(new CurvePoint(0, 0), CurveMapping.ToCurve(new Point(5, 5), new Rect(6, 6, 0, 0)));
    }

    [Fact]
    public void HitTest_FindsAPointWithinTheRadius()
    {
        CurvePoint[] points = [new(0, 0), new(0.25, 0.5), new(1, 1)];

        Assert.Equal(1, CurveMapping.HitTest(points, new Point(60 + 5, 70 - 6), Plot, 8)); // 7.8 px away
        Assert.Equal(0, CurveMapping.HitTest(points, new Point(10, 120), Plot, 8));
        Assert.Equal(2, CurveMapping.HitTest(points, new Point(210, 28), Plot, 8)); // exactly 8 px
    }

    [Fact]
    public void HitTest_MissesBeyondTheRadius()
    {
        CurvePoint[] points = [new(0, 0), new(0.25, 0.5), new(1, 1)];

        Assert.Equal(-1, CurveMapping.HitTest(points, new Point(60, 78.1), Plot, 8));
        Assert.Equal(-1, CurveMapping.HitTest(points, new Point(120, 70), Plot, 8));
    }

    [Fact]
    public void HitTest_PrefersTheNearestPoint()
    {
        CurvePoint[] points = [new(0, 0), new(0.02, 0.02), new(1, 1)]; // 4 px and 2 px apart horizontally/vertically

        Assert.Equal(1, CurveMapping.HitTest(points, new Point(14, 118), Plot, 8));
        Assert.Equal(0, CurveMapping.HitTest(points, new Point(11, 120), Plot, 8));
    }

    [Fact]
    public void DefaultHitRadius_IsEightPixels()
    {
        Assert.Equal(8, CurveMapping.HitRadius);
    }
}
