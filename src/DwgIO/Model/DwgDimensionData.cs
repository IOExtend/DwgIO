namespace DwgIO.Model;

/// <summary>
/// Decoded fields of a <c>DIMENSION_*</c> entity (<c>0x14</c>–<c>0x1A</c>) or an <c>ARC_DIMENSION</c>.
/// <see cref="DwgEntity.TypeName"/> tells the variant. The drawn dimension is the block (<c>*D...</c>) referenced
/// by <see cref="DwgEntity.BlockHeaderHandle"/>.
/// </summary>
/// <remarks>
/// Lengths are in drawing units and angles in radians. A 3D point is in world coordinates (WCS). A 2D point is in
/// the object coordinate system (OCS) of <see cref="Extrusion"/> at <see cref="Elevation"/>. A nullable property is
/// null when the variant or the release does not store it.
/// </remarks>
public sealed class DwgDimensionData
{
    /// <summary>Explicit user override text (DXF group 1, empty or <c>&lt;&gt;</c> uses automatic measurement).</summary>
    public string UserText { get; init; } = string.Empty;

    /// <summary>Computed measurement stored on the dimension (DXF group 42): a length, or an angle in radians for the
    /// angular variants.</summary>
    public double ActualMeasurement { get; init; }

    /// <summary>2D text midpoint (DXF group 11) in OCS coordinates.</summary>
    public DwgPoint2D TextMidPoint { get; init; }

    /// <summary>Elevation of the 2D points along <see cref="Extrusion"/> (their Z in DXF).</summary>
    public double Elevation { get; init; }

    /// <summary>Extrusion normal vector (DXF group 210).</summary>
    public DwgPoint3D Extrusion { get; init; } = new(0, 0, 1);

    /// <summary>
    /// Primary definition point (DXF group 10) in WCS: on the dimension line of linear and aligned dimensions, on the
    /// dimension arc of 3-point angular and arc length dimensions, the end of the second line of a 2-line angular
    /// dimension, the origin of an ordinate dimension, the centre for a radius, and for a diameter the point on the
    /// curve opposite to <see cref="CurvePoint"/>.
    /// </summary>
    public DwgPoint3D DefinitionPoint { get; init; }

    /// <summary>
    /// First point in WCS (DXF group 13): the first extension line origin, the feature location of an ordinate
    /// dimension, or the start of the first line of a 2-line angular dimension. For radius and diameter dimensions it
    /// repeats <see cref="CurvePoint"/> (DXF group 15).
    /// </summary>
    public DwgPoint3D? XLine1Point { get; init; }

    /// <summary>
    /// Second point in WCS (DXF group 14): the second extension line origin, the leader end of an ordinate dimension,
    /// or the end of the first line of a 2-line angular dimension. Null for radius and diameter dimensions.
    /// </summary>
    public DwgPoint3D? XLine2Point { get; init; }

    /// <summary>Raw flags byte as stored. It is not the value of DXF group 70.</summary>
    public int Flags { get; init; }

    /// <summary>Rotation of the text away from its default direction (DXF group 53).</summary>
    public double TextRotationRadians { get; init; }

    /// <summary>Horizontal direction of the dimension (DXF group 51).</summary>
    public double HorizontalDirectionRadians { get; init; }

    /// <summary>Scale of the dimension block.</summary>
    public DwgPoint3D BlockScale { get; init; } = new(1, 1, 1);

    /// <summary>Rotation of the dimension block.</summary>
    public double BlockRotationRadians { get; init; }

    /// <summary>Insertion point of the dimension block (DXF group 12) in OCS coordinates.</summary>
    public DwgPoint2D BlockInsertionPoint { get; init; }

    /// <summary>Attachment point code of the text (DXF group 71), 1 (top left) to 9 (bottom right).</summary>
    public int AttachmentPoint { get; init; }

    /// <summary>Line spacing style code of the text (DXF group 72): 1 at least, 2 exact.</summary>
    public int LineSpacingStyle { get; init; }

    /// <summary>Line spacing factor of the text (DXF group 41).</summary>
    public double LineSpacingFactor { get; init; }

    /// <summary>Whether the first arrow is flipped (DXF group 74). Null before R2007.</summary>
    public bool? FlipArrow1 { get; init; }

    /// <summary>Whether the second arrow is flipped (DXF group 75). Null before R2007.</summary>
    public bool? FlipArrow2 { get; init; }

    /// <summary>Handle of the <c>DIMSTYLE</c> record; null when it is absent or could not be read.</summary>
    public ulong? StyleHandle { get; internal set; }

    /// <summary>Ordinate: true when the X ordinate is measured, false for the Y ordinate.</summary>
    public bool? IsOrdinateX { get; init; }

    /// <summary>Linear and aligned: oblique angle of the extension lines (DXF group 52); 0 when they are not oblique.</summary>
    public double? ExtensionLineAngleRadians { get; init; }

    /// <summary>Linear: rotation of the dimension line (DXF group 50).</summary>
    public double? RotationRadians { get; init; }

    /// <summary>3-point angular and arc length: vertex of the angle or centre of the arc (DXF group 15) in WCS.</summary>
    public DwgPoint3D? VertexPoint { get; init; }

    /// <summary>2-line angular: start of the second line (DXF group 15) in WCS; it ends at <see cref="DefinitionPoint"/>.</summary>
    public DwgPoint3D? SecondLineStartPoint { get; init; }

    /// <summary>2-line angular: point on the dimension arc (DXF group 16) in OCS coordinates.</summary>
    public DwgPoint2D? DimensionArcPoint { get; init; }

    /// <summary>Radius and diameter: point on the circle or arc (DXF group 15) in WCS.</summary>
    public DwgPoint3D? CurvePoint { get; init; }

    /// <summary>Radius and diameter: leader length (DXF group 40).</summary>
    public double? LeaderLength { get; init; }

    /// <summary>Arc length: whether only a part of the arc is measured (DXF group 70).</summary>
    public bool? IsPartialArc { get; init; }

    /// <summary>Arc length: start angle (DXF group 40).</summary>
    public double? ArcStartAngleRadians { get; init; }

    /// <summary>Arc length: end angle (DXF group 41).</summary>
    public double? ArcEndAngleRadians { get; init; }

    /// <summary>Arc length: whether the dimension has a leader (DXF group 71).</summary>
    public bool? HasArcLeader { get; init; }

    /// <summary>Arc length: first leader point (DXF group 16) in WCS, stored even without a leader.</summary>
    public DwgPoint3D? ArcLeaderPoint1 { get; init; }

    /// <summary>Arc length: second leader point (DXF group 17) in WCS, stored even without a leader.</summary>
    public DwgPoint3D? ArcLeaderPoint2 { get; init; }
}
