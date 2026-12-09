using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SimPedals.App.ViewModels;
using SimPedals.Core.Processing;

namespace SimPedals.App.Controls;

/// <summary>
/// Draws and edits a <see cref="ResponseCurve"/>: 10×10 grid, dashed diagonal reference, the curve, its control points
/// and the live point (ring at <see cref="LiveX"/>, <see cref="LiveY"/> with a vertical dotted line; hidden when NaN).
/// Points can be dragged; a double-click on empty space adds a point, on a point removes it (not the endpoints).
/// </summary>
/// <remarks>
/// Changes are not written to <see cref="Curve"/> but handed to <see cref="CommitCommand"/> as a <see cref="CurveEdit"/>
/// (token of the edited axis, the curve it replaces, the new curve). A drag is previewed locally on every mouse move
/// and committed through a <see cref="CurveDragSession"/> (at most every 50 ms and once on release). When
/// <see cref="Curve"/> or <see cref="EditToken"/> changes to something the drag did not produce (another axis was
/// selected, the profile was discarded, ...), the drag is cancelled without committing.
/// </remarks>
public sealed class CurveEditor : FrameworkElement
{
    private const double Inset = 6;
    private const int Segments = 128;
    private const int GridDivisions = 10;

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
        new FrameworkPropertyMetadata(ResponseCurve.Linear, FrameworkPropertyMetadataOptions.AffectsRender, OnCurveChanged));

    public static readonly DependencyProperty EditTokenProperty = DependencyProperty.Register(
        nameof(EditToken), typeof(object), typeof(CurveEditor), new FrameworkPropertyMetadata(null, OnEditTokenChanged));

    public static readonly DependencyProperty CommitCommandProperty = DependencyProperty.Register(
        nameof(CommitCommand), typeof(ICommand), typeof(CurveEditor), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty LiveXProperty = DependencyProperty.Register(
        nameof(LiveX), typeof(double), typeof(CurveEditor),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LiveYProperty = DependencyProperty.Register(
        nameof(LiveY), typeof(double), typeof(CurveEditor),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(
        nameof(IsEditable), typeof(bool), typeof(CurveEditor),
        new FrameworkPropertyMetadata(true, OnIsEditableChanged));

    private CurveDragSession? _drag;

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

    /// <summary>Identifies the edited axis (see <see cref="AxisEditorViewModel.EditToken"/>); copied into every <see cref="CurveEdit"/>.</summary>
    public object? EditToken
    {
        get => GetValue(EditTokenProperty);
        set => SetValue(EditTokenProperty, value);
    }

    /// <summary>Receives every change as a <see cref="CurveEdit"/>.</summary>
    public ICommand? CommitCommand
    {
        get => (ICommand?)GetValue(CommitCommandProperty);
        set => SetValue(CommitCommandProperty, value);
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

    private ResponseCurve Shown => _drag is { IsActive: true } drag ? drag.Preview : Curve ?? ResponseCurve.Linear;

    private Rect Plot => CurveMapping.PlotArea(RenderSize, Inset);

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(size));
        var plot = Plot;
        if (plot.Width <= 0 || plot.Height <= 0) return;

        // Most grid positions fall between device pixels; without guidelines those lines are anti-aliased over two
        // pixels and look dimmer than the rest. The guidelines snap every line to whole device pixels (at any DPI).
        var xs = new double[GridDivisions - 1];
        var ys = new double[GridDivisions - 1];
        var guidelines = new GuidelineSet();
        double half = GridPen.Thickness / 2;
        for (int i = 1; i < GridDivisions; i++)
        {
            xs[i - 1] = plot.Left + plot.Width * i / GridDivisions;
            ys[i - 1] = plot.Top + plot.Height * i / GridDivisions;
            guidelines.GuidelinesX.Add(xs[i - 1] + half);
            guidelines.GuidelinesY.Add(ys[i - 1] + half);
        }
        dc.PushGuidelineSet(guidelines);
        foreach (var x in xs) dc.DrawLine(GridPen, new Point(x, 0), new Point(x, size.Height));
        foreach (var y in ys) dc.DrawLine(GridPen, new Point(0, y), new Point(size.Width, y));
        dc.Pop();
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
            EndDrag(commit: false);
            var changed = hit >= 0 ? curve.WithPointRemoved(hit) : curve.WithPointAdded(CurveMapping.ToCurve(position, plot));
            if (!ReferenceEquals(changed, curve)) Commit(new CurveEdit(EditToken, curve, changed));
        }
        else if (hit >= 0 && CaptureMouse())
        {
            _drag = new CurveDragSession(curve, hit, EditToken);
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (_drag is not { IsActive: true } drag)
        {
            Cursor = IsEditable && CurveMapping.HitTest(Shown.Points, position, Plot) >= 0 ? Cursors.Hand : null;
            return;
        }

        var edit = drag.MoveTo(CurveMapping.ToCurve(position, Plot));
        InvalidateVisual();
        if (edit is not null) Commit(edit);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag is null) return;
        ReleaseMouseCapture(); // finishes the drag in OnLostMouseCapture
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag(commit: true);
    }

    /// <summary>Leaves drag mode; commits the final preview unless cancelled.</summary>
    private void EndDrag(bool commit)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        if (commit && drag.Finish() is { } edit) Commit(edit);
        else drag.Cancel();
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    private void Commit(CurveEdit edit)
    {
        var command = CommitCommand;
        if (command?.CanExecute(edit) == true) command.Execute(edit);
    }

    private static void OnCurveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (CurveEditor)d;
        if (editor._drag is { } drag && e.NewValue is ResponseCurve curve && drag.CancelIfForeign(curve, editor.EditToken))
        {
            editor.EndDrag(commit: false);
        }
    }

    private static void OnEditTokenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (CurveEditor)d;
        if (editor._drag is { } drag && drag.CancelIfForeign(editor.Curve, e.NewValue)) editor.EndDrag(commit: false);
    }

    private static void OnIsEditableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (CurveEditor)d;
        if ((bool)e.NewValue) return;
        editor.Cursor = null;
        editor.EndDrag(commit: false);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
