namespace DwgIO.Model;

/// <summary>
/// A stored edge of a <c>HATCH</c> boundary path: <see cref="DwgHatchLineEdge"/>, <see cref="DwgHatchArcEdge"/>,
/// <see cref="DwgHatchEllipseEdge"/> or <see cref="DwgHatchSplineEdge"/>. Coordinates are 2D OCS, in drawing units.
/// </summary>
public abstract record DwgHatchEdge
{
    private protected DwgHatchEdge()
    {
    }
}

/// <summary>A straight edge.</summary>
/// <param name="Start">Start point.</param>
/// <param name="End">End point.</param>
public sealed record DwgHatchLineEdge(DwgPoint2D Start, DwgPoint2D End) : DwgHatchEdge;

/// <summary>A circular arc edge.</summary>
/// <remarks>
/// The angles are the stored values. For a clockwise edge they are mirrored: the edge runs from the point at
/// <c>-StartAngleRadians</c> to the point at <c>-EndAngleRadians</c>.
/// </remarks>
/// <param name="Center">Centre of the circle.</param>
/// <param name="Radius">Radius.</param>
/// <param name="StartAngleRadians">Stored start angle in radians.</param>
/// <param name="EndAngleRadians">Stored end angle in radians.</param>
/// <param name="IsCounterClockwise">True when the edge runs counter-clockwise.</param>
public sealed record DwgHatchArcEdge(
    DwgPoint2D Center, double Radius, double StartAngleRadians, double EndAngleRadians, bool IsCounterClockwise) : DwgHatchEdge;

/// <summary>An elliptical arc edge.</summary>
/// <remarks>
/// The angles are the stored values, measured as the ellipse parameter from the major axis. For a clockwise edge they
/// are mirrored, as in <see cref="DwgHatchArcEdge"/>.
/// </remarks>
/// <param name="Center">Centre of the ellipse.</param>
/// <param name="MajorAxisEndPoint">End point of the major axis, relative to <paramref name="Center"/>.</param>
/// <param name="AxisRatio">Ratio of the minor to the major axis.</param>
/// <param name="StartAngleRadians">Stored start angle in radians.</param>
/// <param name="EndAngleRadians">Stored end angle in radians.</param>
/// <param name="IsCounterClockwise">True when the edge runs counter-clockwise.</param>
public sealed record DwgHatchEllipseEdge(
    DwgPoint2D Center,
    DwgPoint2D MajorAxisEndPoint,
    double AxisRatio,
    double StartAngleRadians,
    double EndAngleRadians,
    bool IsCounterClockwise) : DwgHatchEdge;

/// <summary>A spline edge.</summary>
/// <param name="Degree">Degree of the curve.</param>
/// <param name="IsRational">True when the control points have weights.</param>
/// <param name="IsPeriodic">Stored periodic flag.</param>
/// <param name="Knots">Knot vector.</param>
/// <param name="ControlPoints">Control points.</param>
/// <param name="Weights">One weight per control point, or null when the spline is not rational.</param>
/// <param name="FitPoints">Fit points; empty when none are stored, as always before AutoCAD 2010.</param>
/// <param name="StartTangent">Start tangent, stored only together with fit points.</param>
/// <param name="EndTangent">End tangent, stored only together with fit points.</param>
public sealed record DwgHatchSplineEdge(
    int Degree,
    bool IsRational,
    bool IsPeriodic,
    IReadOnlyList<double> Knots,
    IReadOnlyList<DwgPoint2D> ControlPoints,
    IReadOnlyList<double>? Weights,
    IReadOnlyList<DwgPoint2D> FitPoints,
    DwgPoint2D? StartTangent,
    DwgPoint2D? EndTangent) : DwgHatchEdge;

/// <summary>A stored vertex of a polyline path of a <c>HATCH</c>, in 2D OCS coordinates.</summary>
/// <param name="X">X coordinate.</param>
/// <param name="Y">Y coordinate.</param>
/// <param name="Bulge">
/// Tangent of a quarter of the angle of the arc to the next vertex, positive when counter-clockwise; 0 for a straight segment.
/// </param>
public readonly record struct DwgHatchVertex(double X, double Y, double Bulge);
