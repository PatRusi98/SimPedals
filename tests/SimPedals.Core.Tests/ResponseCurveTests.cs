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
        foreach (var c in new[] { ResponseCurve.Linear, ResponseCurve.Progressive, ResponseCurve.Degressive, ResponseCurve.SCurve })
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
        var c = ResponseCurve.Create(new[] { new CurvePoint(1, 1), new CurvePoint(0.6, 0.2), new CurvePoint(0, 0), new CurvePoint(0.3, 0.8) });
        Assert.Equal(new[] { 0, 0.3, 0.6, 1.0 }, c.Points.Select(p => p.X));
        Assert.Equal(0.8, c.Points[2].Y);
    }

    [Fact]
    public void Create_RejectsFewerThanTwoPoints()
    {
        Assert.Throws<ArgumentException>(() => ResponseCurve.Create(new[] { new CurvePoint(0, 0) }));
        Assert.Throws<ArgumentException>(() => ResponseCurve.Create(Array.Empty<CurvePoint>()));
    }

    [Fact]
    public void Create_RejectsDuplicateX() =>
        Assert.Throws<ArgumentException>(() =>
            ResponseCurve.Create(new[] { new CurvePoint(0, 0), new CurvePoint(0.5, 0.2), new CurvePoint(0.5, 0.4), new CurvePoint(1, 1) }));

    [Fact]
    public void Evaluate_SteepThenFlat_IsMonotonicWithoutOvershoot()
    {
        var c = ResponseCurve.Create(new[] { new CurvePoint(0, 0), new CurvePoint(0.1, 0.9), new CurvePoint(0.2, 0.91), new CurvePoint(1, 1) });
        double prev = -1;
        for (int i = 0; i <= 1000; i++)
        {
            var y = c.Evaluate(i / 1000.0);
            Assert.True(y >= prev - 1e-12);
            Assert.InRange(y, 0, 1);
            if (i / 1000.0 <= 0.1) Assert.True(y <= 0.9 + 1e-12);
            else if (i / 1000.0 <= 0.2) Assert.InRange(y, 0.9 - 1e-12, 0.91 + 1e-12);
            else Assert.InRange(y, 0.91 - 1e-12, 1 + 1e-12);
            prev = y;
        }
    }

    [Fact]
    public void Evaluate_Plateau_StaysExactlyFlat()
    {
        var c = ResponseCurve.Create(new[] { new CurvePoint(0, 0), new CurvePoint(0.3, 0.5), new CurvePoint(0.7, 0.5), new CurvePoint(1, 1) });
        for (int i = 300; i <= 700; i++)
            Assert.Equal(0.5, c.Evaluate(i / 1000.0));
        double prev = -1;
        for (int i = 0; i <= 1000; i++)
        {
            var y = c.Evaluate(i / 1000.0);
            Assert.True(y >= prev - 1e-12);
            Assert.InRange(y, 0, 1);
            prev = y;
        }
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
        Assert.Equal(0.74, c.Points[1].X, 9);
    }

    [Fact]
    public void WithPointRemoved_CannotRemoveEndpoints() =>
        Assert.Equal(2, ResponseCurve.Linear.WithPointRemoved(0).Points.Count);

    [Fact]
    public void WithPointMoved_TightNeighbours_DoesNotThrow()
    {
        var c = ResponseCurve.Create(new[] { new CurvePoint(0, 0), new CurvePoint(0.5, 0.5), new CurvePoint(0.505, 0.5), new CurvePoint(0.51, 0.5), new CurvePoint(1, 1) });
        var moved = c.WithPointMoved(2, new CurvePoint(0.9, 0.5));
        Assert.Equal(0.505, moved.Points[2].X, 9);
    }

    [Fact]
    public void WithPointMoved_ClampsYBetweenNeighbours_LeavingOthersUnchanged()
    {
        var c = ResponseCurve.SCurve.WithPointMoved(1, new CurvePoint(0.25, 0.95));
        Assert.Equal(0.9, c.Points[1].Y);
        Assert.Equal(ResponseCurve.SCurve.Points[2], c.Points[2]);
        Assert.Equal(ResponseCurve.SCurve.Points[3], c.Points[3]);
        Assert.Equal(ResponseCurve.SCurve.Points[0], c.Points[0]);
    }

    [Fact]
    public void WithPointAdded_InsertsInOrder()
    {
        var c = ResponseCurve.Linear.WithPointAdded(new CurvePoint(0.5, 0.3));
        Assert.Equal(new[] { 0, 0.5, 1.0 }, c.Points.Select(p => p.X));
        Assert.Equal(0.3, c.Points[1].Y);
    }

    [Fact]
    public void WithPointAdded_RejectsOutsideRangeOrTooClose()
    {
        var c = ResponseCurve.Progressive;
        Assert.Same(c, c.WithPointAdded(new CurvePoint(0, 0.5)));
        Assert.Same(c, c.WithPointAdded(new CurvePoint(1, 0.5)));
        Assert.Same(c, c.WithPointAdded(new CurvePoint(-0.2, 0.5)));
        Assert.Same(c, c.WithPointAdded(new CurvePoint(1.2, 0.5)));
        Assert.Same(c, c.WithPointAdded(new CurvePoint(0.505, 0.3)));
    }

    [Fact]
    public void WithPointRemoved_RemovesInteriorPoint()
    {
        var c = ResponseCurve.SCurve.WithPointRemoved(1);
        Assert.Equal(new[] { 0, 0.75, 1.0 }, c.Points.Select(p => p.X));
    }

    [Fact]
    public void Mutators_DoNotChangeOriginal()
    {
        var c = ResponseCurve.SCurve;
        var before = c.Points.ToArray();
        _ = c.WithPointMoved(1, new CurvePoint(0.4, 0.5));
        _ = c.WithPointAdded(new CurvePoint(0.5, 0.5));
        _ = c.WithPointRemoved(1);
        Assert.Equal(before, c.Points);
    }
}
