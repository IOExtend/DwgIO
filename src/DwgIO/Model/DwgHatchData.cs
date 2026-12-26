namespace DwgIO.Model;

/// <summary>
/// A closed or open boundary path of a <c>HATCH</c> entity, in 2D OCS coordinates: as stored in <see cref="Edges"/> or
/// <see cref="Vertices"/>, and sampled in <see cref="Points"/>.
/// </summary>
public sealed class DwgHatchLoop
{
    /// <summary>
    /// Raw AutoCAD boundary path flags: 1 external, 2 polyline path, 4 derived, 8 text box, 16 outermost.
    /// </summary>
    public uint Flags { get; init; }

    /// <summary>True when the boundary loop is explicitly closed.</summary>
    public bool IsClosed { get; init; } = true;

    /// <summary>
    /// Sampled boundary vertices in 2D OCS coordinates. A degenerate path can have fewer than two; it has no outline.
    /// </summary>
    public IReadOnlyList<DwgPoint2D> Points { get; init; } = [];

    /// <summary>Stored edges in path order, or null for a polyline path.</summary>
    public IReadOnlyList<DwgHatchEdge>? Edges { get; init; }

    /// <summary>Stored vertices of a polyline path, or null for a path made of edges.</summary>
    public IReadOnlyList<DwgHatchVertex>? Vertices { get; init; }

    /// <summary>
    /// Handles of the entities the path was created from, in stored order; empty when none are stored. Null when they
    /// could not be read. A stored null reference is 0.
    /// </summary>
    public IReadOnlyList<ulong>? BoundaryHandles { get; internal set; }

    /// <summary>Number of boundary references the record declares for this path.</summary>
    internal uint BoundaryHandleCount { get; init; }
}

/// <summary>One family of parallel lines of a hatch pattern, as stored with the hatch.</summary>
/// <param name="AngleRadians">Line angle in radians.</param>
/// <param name="BasePoint">Point on the first line, in drawing units.</param>
/// <param name="Offset">Offset from one line to the next, in drawing units.</param>
/// <param name="DashLengths">Dash lengths: positive for a dash, negative for a gap, 0 for a dot. Empty for a solid line.</param>
public sealed record DwgHatchPatternLine(
    double AngleRadians, DwgPoint2D BasePoint, DwgPoint2D Offset, IReadOnlyList<double> DashLengths);

/// <summary>A stored gradient colour stop, in the order recorded in the drawing.</summary>
/// <param name="Position">Gradient stop position.</param>
/// <param name="ColorIndex">Stored AutoCAD colour index.</param>
/// <param name="PackedColor">Stored CMC colour value, including its high-byte colour method.</param>
/// <param name="ColorByte">Additional raw colour byte.</param>
public sealed record DwgHatchGradientStop(double Position, ushort ColorIndex, uint PackedColor, byte ColorByte)
{
    /// <summary>The low 24 bits of the packed colour value (RGB for true-colour stops).</summary>
    public uint Rgb => PackedColor & 0xFFFFFF;
}

/// <summary>Stored gradient fill settings, separate from line-pattern settings.</summary>
public sealed class DwgHatchGradient
{
    /// <summary>Stored gradient name.</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Gradient angle in radians.</summary>
    public double AngleRadians { get; init; }
    /// <summary>Stored gradient shift.</summary>
    public double Shift { get; init; }
    /// <summary>True for a single-colour gradient.</summary>
    public bool IsSingleColor { get; init; }
    /// <summary>Stored tint for single-colour gradients.</summary>
    public double Tint { get; init; }
    /// <summary>Colour stops in drawing order.</summary>
    public IReadOnlyList<DwgHatchGradientStop> Stops { get; init; } = [];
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

    /// <summary>Stored gradient settings, or null for a non-gradient hatch.</summary>
    public DwgHatchGradient? Gradient { get; init; }

    /// <summary>True when associated with boundary entities.</summary>
    public bool IsAssociative { get; init; }

    /// <summary>Island detection style: 0 for normal, 1 for outer, or 2 to ignore islands.</summary>
    public int Style { get; init; }

    /// <summary>OCS elevation in drawing units.</summary>
    public double Elevation { get; init; }

    /// <summary>OCS extrusion normal vector.</summary>
    public DwgPoint3D Extrusion { get; init; } = new(0, 0, 1);

    /// <summary>Pattern type: 0 user-defined, 1 predefined or 2 custom. Null when it could not be read.</summary>
    public int? PatternType { get; init; }

    /// <summary>Pattern angle in radians (when not solid).</summary>
    public double AngleRadians { get; init; }

    /// <summary>Pattern scale or spacing (when not solid).</summary>
    public double ScaleSpacing { get; init; } = 1.0;

    /// <summary>True when the pattern is drawn a second time at a right angle. Null for a solid fill, which does not store it.</summary>
    public bool? IsDouble { get; init; }

    /// <summary>
    /// Stored lines of the pattern. Null for a solid fill, which does not store them, or when they could not be read.
    /// </summary>
    public IReadOnlyList<DwgHatchPatternLine>? PatternLines { get; init; }

    /// <summary>Pixel size used to detect the boundary; stored only when a path has the derived flag (4).</summary>
    public double? PixelSize { get; init; }

    /// <summary>Points picked inside the boundary, in 2D OCS coordinates. Null when they could not be read.</summary>
    public IReadOnlyList<DwgPoint2D>? SeedPoints { get; init; }

    /// <summary>All boundary paths of the hatch in stored order, including degenerate ones.</summary>
    public IReadOnlyList<DwgHatchLoop> Loops { get; init; } = [];
}
