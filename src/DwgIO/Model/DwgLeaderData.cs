namespace DwgIO.Model;

/// <summary>
/// Decoded path, annotation reference and style of a <c>LEADER</c> entity (<c>0x2D</c>). Points and vectors are in
/// drawing coordinates (WCS), lengths in drawing units.
/// </summary>
/// <remarks>
/// The fields from <see cref="Origin"/> to <see cref="HasArrowhead"/> follow the path in the record. They are all null
/// when that part could not be read; <see cref="DwgDocument.Diagnostics"/> then has a message for the entity.
/// </remarks>
public sealed class DwgLeaderData
{
    /// <summary>Stored kind of the annotation: 0 MTEXT, 1 TOLERANCE, 2 INSERT, 3 none.</summary>
    public int AnnotationType { get; init; }

    /// <summary>Stored path type: 0 straight segments, 1 spline.</summary>
    public int PathType { get; init; }

    /// <summary>Path points, starting at the arrowhead.</summary>
    public IReadOnlyList<DwgPoint3D> Points { get; init; } = [];

    /// <summary>Origin of the leader plane, normally the first point.</summary>
    public DwgPoint3D? Origin { get; init; }

    /// <summary>Normal of the leader plane (DXF group 210).</summary>
    public DwgPoint3D? Extrusion { get; init; }

    /// <summary>Horizontal direction of the leader (DXF group 211).</summary>
    public DwgPoint3D? XDirection { get; init; }

    /// <summary>Offset of the last point from the insertion point of a block annotation (DXF group 212).</summary>
    public DwgPoint3D? BlockOffset { get; init; }

    /// <summary>Offset of the last point from the annotation (DXF group 213).</summary>
    public DwgPoint3D? AnnotationOffset { get; init; }

    /// <summary>Height of the text annotation (DXF group 40). Null from R2010 on, where it is not stored.</summary>
    public double? TextBoxHeight { get; init; }

    /// <summary>Width of the text annotation (DXF group 41). Null from R2010 on, where it is not stored.</summary>
    public double? TextBoxWidth { get; init; }

    /// <summary>Whether the hook line runs along <see cref="XDirection"/> instead of against it.</summary>
    public bool? IsHookLineOnXDirection { get; init; }

    /// <summary>Whether an arrowhead is drawn at the first point.</summary>
    public bool? HasArrowhead { get; init; }

    /// <summary>Handle of the annotation entity, or null without one.</summary>
    public ulong? AnnotationHandle { get; internal set; }

    /// <summary>Handle of the dimension style (<c>DIMSTYLE</c>).</summary>
    public ulong? StyleHandle { get; internal set; }
}
