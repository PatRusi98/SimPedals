using SimPedals.App.ViewModels;
using SimPedals.Core.Processing;

namespace SimPedals.App.Controls;

/// <summary>
/// The state of one point drag in the <see cref="CurveEditor"/>: every move updates <see cref="Preview"/>, but an edit to
/// commit is handed out at most every <see cref="CommitInterval"/> and once more by <see cref="Finish"/>. Each edit's
/// base is the previous edit's curve (the drag's base for the first), so the editor can tell whether it still applies.
/// </summary>
internal sealed class CurveDragSession
{
    public static readonly TimeSpan CommitInterval = TimeSpan.FromMilliseconds(50);

    private readonly TimeProvider _time;
    private long _lastCommit;

    public CurveDragSession(ResponseCurve curve, int index, object? token, TimeProvider? time = null)
    {
        Base = curve ?? throw new ArgumentNullException(nameof(curve));
        Committed = curve;
        Preview = curve;
        Index = index;
        Token = token;
        _time = time ?? TimeProvider.System;
        _lastCommit = _time.GetTimestamp();
    }

    /// <summary>The curve when the drag started.</summary>
    public ResponseCurve Base { get; }

    /// <summary>The curve of the last edit handed out (<see cref="Base"/> before the first).</summary>
    public ResponseCurve Committed { get; private set; }

    /// <summary>The curve with the dragged point where the mouse is.</summary>
    public ResponseCurve Preview { get; private set; }

    public int Index { get; }

    /// <summary>The editor's token when the drag started.</summary>
    public object? Token { get; }

    /// <summary>False after <see cref="Finish"/> or <see cref="Cancel"/>.</summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>Moves the point; returns an edit to commit when the last one is at least <see cref="CommitInterval"/> old.</summary>
    public CurveEdit? MoveTo(CurvePoint point)
    {
        if (!IsActive) return null;
        Preview = Base.WithPointMoved(Index, point);
        return _time.GetElapsedTime(_lastCommit) < CommitInterval ? null : CommitPreview();
    }

    /// <summary>Ends the drag; returns the edit for the final preview unless it was already committed.</summary>
    public CurveEdit? Finish()
    {
        if (!IsActive) return null;
        IsActive = false;
        return ReferenceEquals(Preview, Committed) ? null : CommitPreview();
    }

    /// <summary>Ends the drag without committing anything more.</summary>
    public void Cancel() => IsActive = false;

    /// <summary>
    /// Cancels the drag when the control was handed a curve or token this drag did not produce (another axis was
    /// selected, the profile was discarded or switched, ...). Returns true if it cancelled.
    /// </summary>
    public bool CancelIfForeign(ResponseCurve curve, object? token)
    {
        if (!IsActive || (ReferenceEquals(curve, Committed) && ReferenceEquals(token, Token))) return false;
        Cancel();
        return true;
    }

    private CurveEdit CommitPreview()
    {
        var edit = new CurveEdit(Token, Committed, Preview);
        Committed = Preview;
        _lastCommit = _time.GetTimestamp();
        return edit;
    }
}
