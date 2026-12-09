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

    /// <summary>Pattern angle in radians (when not solid).</summary>
    public double AngleRadians { get; init; }

    /// <summary>Pattern scale or spacing (when not solid).</summary>
    public double ScaleSpacing { get; init; } = 1.0;

    /// <summary>Decoded boundary paths of the hatch.</summary>
    public IReadOnlyList<DwgHatchLoop> Loops { get; init; } = [];
}
