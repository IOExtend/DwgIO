namespace DwgIO.Model;

/// <summary>
/// Decoded metadata and definition points of a <c>DIMENSION_*</c> entity (<c>0x14</c>–<c>0x1A</c>).
/// Its rendered geometry block (<c>*D...</c>) is referenced via <see cref="DwgEntity.BlockHeaderHandle"/>.
/// </summary>
public sealed class DwgDimensionData
{
    /// <summary>Explicit user override text (DXF group 1, empty or <c>&lt;&gt;</c> uses automatic measurement).</summary>
    public string UserText { get; init; } = string.Empty;

    /// <summary>Computed measurement stored on the dimension (DXF group 42).</summary>
    public double ActualMeasurement { get; init; }

    /// <summary>2D text midpoint (DXF group 11) in OCS coordinates.</summary>
    public DwgPoint2D TextMidPoint { get; init; }

    /// <summary>Elevation along the extrusion normal (DXF group 31).</summary>
    public double Elevation { get; init; }

    /// <summary>Extrusion normal vector (DXF group 210).</summary>
    public DwgPoint3D Extrusion { get; init; } = new(0, 0, 1);

    /// <summary>Primary definition point (DXF group 10).</summary>
    public DwgPoint3D DefinitionPoint { get; init; }

    /// <summary>Optional first extension-line origin (DXF group 13, populated for linear/aligned/angular dimensions).</summary>
    public DwgPoint3D? XLine1Point { get; init; }

    /// <summary>Optional second extension-line origin (DXF group 14, populated for linear/aligned/angular dimensions).</summary>
    public DwgPoint3D? XLine2Point { get; init; }

    /// <summary>Raw dimension flags byte.</summary>
    public int Flags { get; init; }
}
