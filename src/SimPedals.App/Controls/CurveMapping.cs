using System.Windows;
using SimPedals.Core.Processing;

namespace SimPedals.App.Controls;

/// <summary>
/// Pure geometry of the <see cref="CurveEditor"/>: mapping between curve coordinates ([0,1]², Y up) and pixels
/// inside the plot rectangle (Y down), and hit-testing of control points.
/// </summary>
internal static class CurveMapping
{
    /// <summary>A control point is grabbed when the mouse is at most this many pixels away from it.</summary>
    public const double HitRadius = 8;

    /// <summary>The plot rectangle: the control's area shrunk by <paramref name="inset"/> on every side (so edge points stay visible).</summary>
    public static Rect PlotArea(Size size, double inset) =>
        new(inset, inset, Math.Max(0, size.Width - 2 * inset), Math.Max(0, size.Height - 2 * inset));

    public static Point ToPixel(CurvePoint point, Rect plot) =>
        new(plot.Left + point.X * plot.Width, plot.Bottom - point.Y * plot.Height);

    /// <summary>The curve coordinates under a pixel, clamped to [0,1]; the origin when the plot is empty.</summary>
    public static CurvePoint ToCurve(Point pixel, Rect plot)
    {
        if (plot.Width <= 0 || plot.Height <= 0) return new CurvePoint(0, 0);
        return new CurvePoint(
            Math.Clamp((pixel.X - plot.Left) / plot.Width, 0, 1),
            Math.Clamp((plot.Bottom - pixel.Y) / plot.Height, 0, 1));
    }

    /// <summary>Index of the point nearest to <paramref name="pixel"/> within <paramref name="radius"/> pixels, or -1.</summary>
    public static int HitTest(IReadOnlyList<CurvePoint> points, Point pixel, Rect plot, double radius = HitRadius)
    {
        ArgumentNullException.ThrowIfNull(points);
        int best = -1;
        double bestDistance = radius;
        for (int i = 0; i < points.Count; i++)
        {
            double distance = (ToPixel(points[i], plot) - pixel).Length;
            if (distance <= bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }
        return best;
    }
}
