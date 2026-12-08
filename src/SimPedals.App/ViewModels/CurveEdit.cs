using SimPedals.Core.Processing;

namespace SimPedals.App.ViewModels;

/// <summary>
/// A curve change made in the curve control: <paramref name="Curve"/> replaces <paramref name="Base"/> on the axis that
/// <paramref name="Token"/> (<see cref="AxisEditorViewModel.EditToken"/> when the edit started) stands for.
/// The editor rejects it when the token or the base is no longer current.
/// </summary>
public sealed record CurveEdit(object? Token, ResponseCurve Base, ResponseCurve Curve);
