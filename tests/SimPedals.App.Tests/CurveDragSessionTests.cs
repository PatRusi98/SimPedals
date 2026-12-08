using SimPedals.App.Controls;
using SimPedals.App.Tests.Fakes;
using SimPedals.App.ViewModels;
using SimPedals.Core.Processing;

namespace SimPedals.App.Tests;

public sealed class CurveDragSessionTests
{
    private static readonly ResponseCurve Start = ResponseCurve.Linear.WithPointAdded(new CurvePoint(0.5, 0.5));
    private readonly ManualTimeProvider _time = new();
    private readonly object _token = new();

    private CurveDragSession Begin() => new(Start, 1, _token, _time);

    private void Advance(int ms) => _time.Advance(TimeSpan.FromMilliseconds(ms));

    [Fact]
    public void Preview_FollowsEveryMove()
    {
        var drag = Begin();

        drag.MoveTo(new CurvePoint(0.6, 0.3));

        Assert.Equal(new CurvePoint(0.6, 0.3), drag.Preview.Points[1]);
        Assert.Same(Start, drag.Base);
    }

    [Fact]
    public void Finish_CommitsTheFinalPreview_AgainstTheDragBase()
    {
        var drag = Begin();
        Assert.Null(drag.MoveTo(new CurvePoint(0.6, 0.3))); // within the first 50 ms

        var edit = drag.Finish();

        Assert.NotNull(edit);
        Assert.Same(_token, edit.Token);
        Assert.Same(Start, edit.Base);
        Assert.Same(drag.Preview, edit.Curve);
        Assert.False(drag.IsActive);
    }

    [Fact]
    public void Throttle_CommitsAtMostEvery50Ms_AndEachEditStartsFromThePreviousOne()
    {
        var drag = Begin();
        var edits = new List<CurveEdit>();
        void Move(int ms, double y)
        {
            Advance(ms);
            if (drag.MoveTo(new CurvePoint(0.5, y)) is { } edit) edits.Add(edit);
        }

        Move(10, 0.45);
        Move(10, 0.40);
        Move(30, 0.35); // 50 ms since the start
        Move(10, 0.30);
        Move(10, 0.25);
        Move(30, 0.20); // 50 ms since the last commit
        Move(5, 0.15);
        if (drag.Finish() is { } final) edits.Add(final);

        Assert.Equal([0.35, 0.20, 0.15], edits.Select(e => e.Curve.Points[1].Y));
        Assert.Same(Start, edits[0].Base);
        Assert.Same(edits[0].Curve, edits[1].Base);
        Assert.Same(edits[1].Curve, edits[2].Base);
    }

    [Fact]
    public void Finish_WhenTheLastMoveWasAlreadyCommitted_CommitsNothingMore()
    {
        var drag = Begin();
        Advance(50);
        var committed = drag.MoveTo(new CurvePoint(0.5, 0.2));
        Assert.NotNull(committed);

        Assert.Null(drag.Finish());
        Assert.Same(committed.Curve, drag.Committed);
    }

    [Fact]
    public void Finish_WithoutMoving_CommitsNothing()
    {
        Assert.Null(Begin().Finish());
    }

    [Fact]
    public void Cancel_CommitsNothing_AndIgnoresLaterMoves()
    {
        var drag = Begin();
        drag.MoveTo(new CurvePoint(0.6, 0.3));

        drag.Cancel();
        Advance(100);

        Assert.False(drag.IsActive);
        Assert.Null(drag.MoveTo(new CurvePoint(0.7, 0.4)));
        Assert.Null(drag.Finish());
    }

    [Fact]
    public void ACurveTheDragDidNotWrite_Cancels()
    {
        var drag = Begin();
        drag.MoveTo(new CurvePoint(0.6, 0.3));

        Assert.True(drag.CancelIfForeign(ResponseCurve.Progressive, _token));

        Assert.False(drag.IsActive);
        Assert.Null(drag.Finish());
    }

    [Fact]
    public void ADifferentToken_Cancels()
    {
        var drag = Begin();

        Assert.True(drag.CancelIfForeign(Start, new object()));

        Assert.False(drag.IsActive);
    }

    [Fact]
    public void TheDragsOwnCommittedCurve_DoesNotCancel()
    {
        var drag = Begin();
        Assert.False(drag.CancelIfForeign(Start, _token));

        Advance(50);
        var edit = drag.MoveTo(new CurvePoint(0.5, 0.2))!;

        Assert.False(drag.CancelIfForeign(edit.Curve, _token));
        Assert.True(drag.IsActive);
    }
}
