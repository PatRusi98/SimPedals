using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SimPedals.Core.Processing;

namespace SimPedals.App.Controls;

/// <summary>
/// Draws and edits a <see cref="ResponseCurve"/>: 4×4 grid, dashed diagonal reference, the curve, its control points
/// and the live point (ring at <see cref="LiveX"/>, <see cref="LiveY"/> with a vertical dotted line; hidden when NaN).
/// Points can be dragged; a double-click on empty space adds a point, on a point removes it (not the endpoints).
/// </summary>
/// <remarks>
/// A drag is previewed locally on every mouse move, but <see cref="Curve"/> (bound two-way to the working profile) is
/// written at most every <see cref="DragCommitInterval"/> and once when the button is released.
/// </remarks>
public sealed class CurveEditor : FrameworkElement
{
    internal static readonly TimeSpan DragCommitInterval = TimeSpan.FromMilliseconds(50);

    private const double Inset = 6;
    private const int Segments = 128;

    private static readonly Brush BackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1A)));
    private static readonly Pen GridPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x31))), 1));
    private static readonly Pen DiagonalPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x4A))), 1)
    {
        DashStyle = new DashStyle([3, 3], 0),
    });
    private static readonly Pen CurvePen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x4D, 0xA3, 0xFF))), 2.5)
    {
        LineJoin = PenLineJoin.Round,
    });
    private static readonly Brush PointBrush = Brushes.White;
    private static readonly Brush LiveBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x2E)));
    private static readonly Pen LiveLinePen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xB0, 0x2E))), 1)
    {
        DashStyle = new DashStyle([2, 3], 0),
    });
    private static readonly Pen LiveRingPen = Frozen(new Pen(LiveBrush, 2));

    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve), typeof(ResponseCurve), typeof(CurveEditor),
        new FrameworkPropertyMetadata(ResponseCurve.Linear,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LiveXProperty = DependencyProperty.Register(
        nameof(LiveX), typeof(double), typeof(CurveEditor),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LiveYProperty = DependencyProperty.Register(
        nameof(LiveY), typeof(double), typeof(CurveEditor),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(
        nameof(IsEditable), typeof(bool), typeof(CurveEditor),
        new FrameworkPropertyMetadata(true, OnIsEditableChanged));

    // Drag state: the point index, the curve when the drag started, the previewed curve and when Curve was last written.
    private int _dragIndex = -1;
    private ResponseCurve? _dragBase;
    private ResponseCurve? _preview;
    private long _lastCommit;

    public CurveEditor()
    {
        Focusable = false;
        ClipToBounds = true;
    }

    public ResponseCurve Curve
    {
        get => (ResponseCurve)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    /// <summary>Normalised input of the live point; NaN hides it.</summary>
    public double LiveX
    {
        get => (double)GetValue(LiveXProperty);
        set => SetValue(LiveXProperty, value);
    }

    /// <summary>Curve output of the live point; NaN hides it.</summary>
    public double LiveY
    {
        get => (double)GetValue(LiveYProperty);
        set => SetValue(LiveYProperty, value);
    }

    /// <summary>Points can be dragged, added and removed.</summary>
    public bool IsEditable
    {
        get => (bool)GetValue(IsEditableProperty);
        set => SetValue(IsEditableProperty, value);
    }

    private ResponseCurve Shown => _preview ?? Curve ?? ResponseCurve.Linear;

    private Rect Plot => CurveMapping.PlotArea(RenderSize, Inset);

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(size));
        var plot = Plot;
        if (plot.Width <= 0 || plot.Height <= 0) return;

        for (int i = 1; i < 4; i++)
        {
            double x = plot.Left + plot.Width * i / 4, y = plot.Top + plot.Height * i / 4;
            dc.DrawLine(GridPen, new Point(x, 0), new Point(x, size.Height));
            dc.DrawLine(GridPen, new Point(0, y), new Point(size.Width, y));
        }
        dc.DrawLine(DiagonalPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Top));

        var curve = Shown;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(CurveMapping.ToPixel(new CurvePoint(0, curve.Evaluate(0)), plot), isFilled: false, isClosed: false);
            for (int i = 1; i <= Segments; i++)
            {
                double t = (double)i / Segments;
                g.LineTo(CurveMapping.ToPixel(new CurvePoint(t, curve.Evaluate(t)), plot), isStroked: true, isSmoothJoin: true);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, CurvePen, geometry);

        foreach (var point in curve.Points) dc.DrawEllipse(PointBrush, null, CurveMapping.ToPixel(point, plot), 4.5, 4.5);

        double liveX = LiveX, liveY = LiveY;
        if (!double.IsNaN(liveX) && !double.IsNaN(liveY))
        {
            var live = CurveMapping.ToPixel(new CurvePoint(Math.Clamp(liveX, 0, 1), Math.Clamp(liveY, 0, 1)), plot);
            dc.DrawLine(LiveLinePen, new Point(live.X, 0), new Point(live.X, size.Height));
            dc.DrawEllipse(null, LiveRingPen, live, 6, 6);
        }
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint); // the whole area takes mouse input, not only the drawn strokes

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEditable) return;
        var plot = Plot;
        var position = e.GetPosition(this);
        var curve = Curve ?? ResponseCurve.Linear;
        int hit = CurveMapping.HitTest(curve.Points, position, plot);

        if (e.ClickCount == 2)
        {
            EndDrag();
            Commit(hit >= 0 ? curve.WithPointRemoved(hit) : curve.WithPointAdded(CurveMapping.ToCurve(position, plot)));
        }
        else if (hit >= 0 && CaptureMouse())
        {
            _dragIndex = hit;
            _dragBase = curve;
            _preview = curve;
            _lastCommit = Stopwatch.GetTimestamp();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (_dragBase is null)
        {
            Cursor = IsEditable && CurveMapping.HitTest(Shown.Points, position, Plot) >= 0 ? Cursors.Hand : null;
            return;
        }

        _preview = _dragBase.WithPointMoved(_dragIndex, CurveMapping.ToCurve(position, Plot));
        InvalidateVisual();
        if (Stopwatch.GetElapsedTime(_lastCommit) >= DragCommitInterval)
        {
            Commit(_preview);
            _lastCommit = Stopwatch.GetTimestamp();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragBase is null) return;
        ReleaseMouseCapture(); // ends the drag in OnLostMouseCapture
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    /// <summary>Writes the previewed curve (if it differs) and leaves drag mode.</summary>
    private void EndDrag()
    {
        if (_dragBase is null) return;
        var final = _preview;
        _dragBase = null;
        _preview = null;
        _dragIndex = -1;
        if (final is not null) Commit(final);
        InvalidateVisual();
    }

    private void Commit(ResponseCurve curve)
    {
        if (!ReferenceEquals(curve, Curve)) SetCurrentValue(CurveProperty, curve);
    }

    private static void OnIsEditableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (CurveEditor)d;
        if ((bool)e.NewValue) return;
        editor.Cursor = null;
        if (editor.IsMouseCaptured) editor.ReleaseMouseCapture();
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
