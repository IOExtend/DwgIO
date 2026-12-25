namespace DwgIO.Model;

/// <summary>Stored placement of an <c>INSERT</c> (<c>0x07</c>) or <c>MINSERT</c> (<c>0x08</c>) block reference.</summary>
public sealed class DwgInsertData
{
    /// <summary>Insertion point (DXF 10) in the object coordinate system of <see cref="Extrusion"/>, in drawing units.</summary>
    public required DwgPoint3D InsertionPoint { get; init; }

    /// <summary>X, Y and Z scale factors (DXF 41, 42 and 43).</summary>
    public required DwgPoint3D Scale { get; init; }

    /// <summary>Rotation about the extrusion direction (DXF 50), in radians.</summary>
    public required double Rotation { get; init; }

    /// <summary>Extrusion direction (DXF 210).</summary>
    public required DwgPoint3D Extrusion { get; init; }

    /// <summary>Whether <c>ATTRIB</c> records and a <c>SEQEND</c> follow the reference (DXF 66).</summary>
    public required bool HasAttributes { get; init; }

    /// <summary>Number of <c>MINSERT</c> columns (DXF 70); 1 for <c>INSERT</c>.</summary>
    public int ColumnCount { get; init; } = 1;

    /// <summary>Number of <c>MINSERT</c> rows (DXF 71); 1 for <c>INSERT</c>.</summary>
    public int RowCount { get; init; } = 1;

    /// <summary>Distance between <c>MINSERT</c> columns (DXF 44), in drawing units; 0 for <c>INSERT</c>.</summary>
    public double ColumnSpacing { get; init; }

    /// <summary>Distance between <c>MINSERT</c> rows (DXF 45), in drawing units; 0 for <c>INSERT</c>.</summary>
    public double RowSpacing { get; init; }
}
