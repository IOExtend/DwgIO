namespace DwgIO.Model;

/// <summary>
/// The stored definition of a <c>SPLINE</c> entity (<c>0x24</c>): either control points with knots, or fit points.
/// The lists of the other form are empty and its values null. Points and tangents are in world coordinates (WCS),
/// lengths in drawing units. <see cref="DwgEntity.Geometry"/> holds the sampled curve of a control-point spline,
/// or the fit points themselves.
/// </summary>
public sealed class DwgSplineData
{
    /// <summary>Stored polynomial degree.</summary>
    public int Degree { get; init; }

    /// <summary>
    /// Stored rational flag of a control-point spline; false for fit points. <see cref="Weights"/>, not this flag,
    /// tells whether weights are stored.
    /// </summary>
    public bool IsRational { get; init; }

    /// <summary>
    /// Whether the curve is closed. Fit-point splines store this since AutoCAD 2013; for older drawings it is false.
    /// </summary>
    public bool IsClosed { get; init; }

    /// <summary>Stored periodic flag of a control-point spline; false for fit points.</summary>
    public bool IsPeriodic { get; init; }

    /// <summary>Knot vector; empty for a fit-point spline.</summary>
    public IReadOnlyList<double> Knots { get; init; } = [];

    /// <summary>Control points in WCS; empty for a fit-point spline.</summary>
    public IReadOnlyList<DwgPoint3D> ControlPoints { get; init; } = [];

    /// <summary>One weight per control point, or null when the record stores none.</summary>
    public IReadOnlyList<double>? Weights { get; init; }

    /// <summary>Stored knot tolerance of a control-point spline.</summary>
    public double? KnotTolerance { get; init; }

    /// <summary>Stored control-point tolerance of a control-point spline.</summary>
    public double? ControlTolerance { get; init; }

    /// <summary>Points the curve passes through, in WCS; empty for a control-point spline.</summary>
    public IReadOnlyList<DwgPoint3D> FitPoints { get; init; } = [];

    /// <summary>Stored fit tolerance of a fit-point spline.</summary>
    public double? FitTolerance { get; init; }

    /// <summary>Stored start tangent vector of a fit-point spline, in WCS.</summary>
    public DwgPoint3D? StartTangent { get; init; }

    /// <summary>Stored end tangent vector of a fit-point spline, in WCS.</summary>
    public DwgPoint3D? EndTangent { get; init; }

    /// <summary>Raw spline flags, stored since AutoCAD 2013: bit 0 marks fit points, bit 2 a closed curve.</summary>
    public uint? SplineFlags { get; init; }

    /// <summary>
    /// Raw knot parameterization code, stored since AutoCAD 2013. With 15 the record holds control points and knots.
    /// </summary>
    public uint? KnotParameterization { get; init; }
}
