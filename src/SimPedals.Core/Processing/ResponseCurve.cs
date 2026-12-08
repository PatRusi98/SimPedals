namespace SimPedals.Core.Processing;

/// <summary>
/// Immutable monotone response curve mapping a normalised input [0,1] to a normalised output [0,1].
/// Control points are sorted by X (strictly increasing), clamped to [0,1], have non-decreasing Y,
/// and the first/last points are pinned at X = 0 and X = 1. Evaluation uses monotone cubic
/// Hermite interpolation (Fritsch-Carlson), which reduces to a straight line for two points.
/// </summary>
public sealed class ResponseCurve
{
    /// <summary>Minimum X distance kept between neighbouring points.</summary>
    private const double MinGap = 0.01;

    private readonly CurvePoint[] _points;
    private readonly double[] _tangents;

    public static ResponseCurve Linear { get; } = Create([new(0, 0), new(1, 1)]);
    public static ResponseCurve Progressive { get; } = Create([new(0, 0), new(0.5, 0.25), new(1, 1)]);
    public static ResponseCurve Degressive { get; } = Create([new(0, 0), new(0.5, 0.75), new(1, 1)]);
    public static ResponseCurve SCurve { get; } = Create([new(0, 0), new(0.25, 0.1), new(0.75, 0.9), new(1, 1)]);

    public IReadOnlyList<CurvePoint> Points => _points;

    private ResponseCurve(CurvePoint[] points)
    {
        _points = points;
        _tangents = ComputeTangents(points);
    }

    /// <summary>
    /// Builds a curve from arbitrary points: clamps to [0,1], sorts by X and forces non-decreasing Y.
    /// Throws <see cref="ArgumentException"/> if there are fewer than two points, the first X is not 0,
    /// the last X is not 1, or two points share the same X.
    /// </summary>
    public static ResponseCurve Create(IEnumerable<CurvePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var list = points
            .Select(p => new CurvePoint(Clamp01(p.X), Clamp01(p.Y)))
            .OrderBy(p => p.X)
            .ToArray();

        if (list.Length < 2)
            throw new ArgumentException("A curve needs at least two points.", nameof(points));
        if (list[0].X != 0 || list[^1].X != 1)
            throw new ArgumentException("First point must have X = 0 and last point X = 1.", nameof(points));
        for (int i = 1; i < list.Length; i++)
        {
            if (list[i].X <= list[i - 1].X)
                throw new ArgumentException("Point X values must be distinct.", nameof(points));
            if (list[i].Y < list[i - 1].Y)
                list[i] = list[i] with { Y = list[i - 1].Y };
        }
        return new ResponseCurve(list);
    }

    /// <summary>Evaluates the curve; the input is clamped to [0,1].</summary>
    public double Evaluate(double t)
    {
        t = Clamp01(t);
        int k = 0;
        while (k < _points.Length - 2 && t > _points[k + 1].X) k++;

        var p0 = _points[k];
        var p1 = _points[k + 1];
        double h = p1.X - p0.X;
        double s = (t - p0.X) / h;
        double s2 = s * s, s3 = s2 * s;
        double y = (2 * s3 - 3 * s2 + 1) * p0.Y
                 + (s3 - 2 * s2 + s) * h * _tangents[k]
                 + (-2 * s3 + 3 * s2) * p1.Y
                 + (s3 - s2) * h * _tangents[k + 1];
        return Clamp01(y);
    }

    /// <summary>
    /// Returns a copy with the point at <paramref name="index"/> moved. Endpoints keep their X (only Y moves);
    /// interior points cannot come closer than 0.01 to their neighbours, and Y is clamped between the neighbours' Y values. Out-of-range index returns this curve.
    /// </summary>
    public ResponseCurve WithPointMoved(int index, CurvePoint p)
    {
        if (index < 0 || index >= _points.Length) return this;
        var copy = (CurvePoint[])_points.Clone();
        double x;
        if (index == 0) x = 0;
        else if (index == _points.Length - 1) x = 1;
        else
        {
            double lo = _points[index - 1].X + MinGap, hi = _points[index + 1].X - MinGap;
            // Neighbours closer than 2 * MinGap (legal via Create): pin to their midpoint instead of throwing.
            x = lo > hi ? (_points[index - 1].X + _points[index + 1].X) / 2 : Math.Clamp(p.X, lo, hi);
        }
        // Y stays between the neighbours so a drag never changes any other point.
        double minY = index > 0 ? _points[index - 1].Y : 0;
        double maxY = index < _points.Length - 1 ? _points[index + 1].Y : 1;
        copy[index] = new CurvePoint(x, Math.Clamp(p.Y, minY, maxY));
        return Create(copy);
    }

    /// <summary>
    /// Returns a copy with an extra point. Returns this curve unchanged if the point's X is not strictly
    /// inside (0,1) or lies within 0.01 of an existing point.
    /// </summary>
    public ResponseCurve WithPointAdded(CurvePoint p)
    {
        if (p.X <= 0 || p.X >= 1 || _points.Any(q => Math.Abs(q.X - p.X) < MinGap)) return this;
        return Create(_points.Append(p));
    }

    /// <summary>Returns a copy without the point at <paramref name="index"/>; endpoints cannot be removed.</summary>
    public ResponseCurve WithPointRemoved(int index)
    {
        if (index <= 0 || index >= _points.Length - 1) return this;
        return Create(_points.Where((_, i) => i != index));
    }

    private static double Clamp01(double v) => Math.Clamp(v, 0, 1);

    // Fritsch-Carlson monotone tangents.
    private static double[] ComputeTangents(CurvePoint[] pts)
    {
        int n = pts.Length;
        var d = new double[n - 1];
        for (int k = 0; k < n - 1; k++)
            d[k] = (pts[k + 1].Y - pts[k].Y) / (pts[k + 1].X - pts[k].X);

        var m = new double[n];
        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (int k = 1; k < n - 1; k++)
            m[k] = d[k - 1] * d[k] <= 0 ? 0 : (d[k - 1] + d[k]) / 2;

        for (int k = 0; k < n - 1; k++)
        {
            if (d[k] == 0)
            {
                m[k] = 0;
                m[k + 1] = 0;
                continue;
            }
            double a = m[k] / d[k], b = m[k + 1] / d[k];
            double sum = a * a + b * b;
            if (sum > 9)
            {
                double tau = 3 / Math.Sqrt(sum);
                m[k] = tau * a * d[k];
                m[k + 1] = tau * b * d[k];
            }
        }
        return m;
    }
}

