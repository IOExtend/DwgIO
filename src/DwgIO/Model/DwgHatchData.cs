namespace DwgIO.Model;

/// <summary>
/// A sampled closed or open boundary loop belonging to a <c>HATCH</c> entity, in 2D OCS coordinates.
/// </summary>
public sealed class DwgHatchLoop
{
    /// <summary>Raw AutoCAD boundary path flags (bit 2 indicates a polyline boundary path).</summary>
    public uint Flags { get; init; }

    /// <summary>True when the boundary loop is explicitly closed.</summary>
    public bool IsClosed { get; init; } = true;

    /// <summary>Sampled boundary vertices in 2D OCS coordinates.</summary>
    public IReadOnlyList<DwgPoint2D> Points { get; init; } = [];
}

/// <summary>
/// Decoded boundary paths, pattern metadata and fill plane of a <c>HATCH</c> entity (<c>0x4E</c>).
/// </summary>
public sealed class DwgHatchData
{
    /// <summary>Pattern name (e.g. <c>SOLID</c>, <c>ANSI31</c>).</summary>
    public string PatternName { get; init; } = string.Empty;

    /// <summary>The stored solid-fill flag, which may also be set on a gradient.</summary>
    public bool IsSolidFill { get; init; }

    /// <summary>True when the hatch uses a gradient fill.</summary>
    public bool IsGradient { get; init; }

    /// <summary>True when associated with boundary entities.</summary>
    public bool IsAssociative { get; init; }

    /// <summary>Island detection style: 0 for normal, 1 for outer, or 2 to ignore islands.</summary>
    public int Style { get; init; }

    /// <summary>OCS elevation in drawing units.</summary>
    public double Elevation { get; init; }

    /// <summary>OCS extrusion normal vector.</summary>
    public DwgPoint3D Extrusion { get; init; } = new(0, 0, 1);

    /// <summary>Pattern angle in radians (when not solid).</summary>
    public double AngleRadians { get; init; }

    /// <summary>Pattern scale or spacing (when not solid).</summary>
    public double ScaleSpacing { get; init; } = 1.0;

    /// <summary>Decoded boundary paths of the hatch.</summary>
    public IReadOnlyList<DwgHatchLoop> Loops { get; init; } = [];
}
