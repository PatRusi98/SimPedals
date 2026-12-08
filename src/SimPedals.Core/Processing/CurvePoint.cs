namespace SimPedals.Core.Processing;

/// <summary>A control point of a <see cref="ResponseCurve"/>, in normalised [0,1] coordinates.</summary>
public readonly record struct CurvePoint(double X, double Y);
