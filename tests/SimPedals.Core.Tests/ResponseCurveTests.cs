using SimPedals.Core.Processing;

namespace SimPedals.Core.Tests;

public class ResponseCurveTests
{
    [Fact]
    public void Linear_IsIdentity()
    {
        foreach (var t in new[] { 0, .25, .5, 1.0 })
            Assert.Equal(t, ResponseCurve.Linear.Evaluate(t), 6);
    }

    [Fact]
    public void Evaluate_PassesThroughEveryPoint()
    {
        var c = ResponseCurve.SCurve;
        foreach (var p in c.Points)
            Assert.Equal(p.Y, c.Evaluate(p.X), 6);
    }

    [Fact]
    public void Evaluate_IsMonotonic()
    {
        foreach (var c in new[] { ResponseCurve.Progressive, ResponseCurve.Degressive, ResponseCurve.SCurve })
        {
            double prev = -1;
            for (int i = 0; i <= 1000; i++)
            {
                var y = c.Evaluate(i / 1000.0);
                Assert.True(y >= prev - 1e-12);
                prev = y;
            }
        }
    }

    [Fact]
    public void Evaluate_ClampsInput()
    {
        Assert.Equal(0, ResponseCurve.Linear.Evaluate(-0.5));
        Assert.Equal(1, ResponseCurve.Linear.Evaluate(1.5));
    }

    [Fact]
    public void Create_RejectsFirstXNotZeroOrLastXNotOne() =>
        Assert.Throws<ArgumentException>(() =>
            ResponseCurve.Create(new[] { new CurvePoint(0.1, 0), new CurvePoint(1, 1) }));

    [Fact]
    public void Create_SortsAndForcesNonDecreasingY()
    {
        var c = ResponseCurve.Create(new[] { new CurvePoint(1, 1), new CurvePoint(0, 0), new CurvePoint(0.5, 1.2) });
        Assert.Equal(new[] { 0, 0.5, 1.0 }, c.Points.Select(p => p.X));
        Assert.True(c.Points[1].Y <= c.Points[2].Y);
    }

    [Fact]
    public void WithPointMoved_KeepsEndpointsXFixed()
    {
        var c = ResponseCurve.Linear.WithPointMoved(0, new CurvePoint(0.3, 0.2));
        Assert.Equal(0, c.Points[0].X);
        Assert.Equal(0.2, c.Points[0].Y);
    }

    [Fact]
    public void WithPointMoved_CannotCrossNeighbours()
    {
        var c = ResponseCurve.SCurve.WithPointMoved(1, new CurvePoint(0.9, 0.1));
        Assert.True(c.Points[1].X < c.Points[2].X);
    }

    [Fact]
    public void WithPointRemoved_CannotRemoveEndpoints() =>
        Assert.Equal(2, ResponseCurve.Linear.WithPointRemoved(0).Points.Count);
}
