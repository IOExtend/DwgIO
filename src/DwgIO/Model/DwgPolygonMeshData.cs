namespace DwgIO.Model;

/// <summary>The complete vertices and grid settings of a polygon mesh (<c>POLYLINE_MESH</c>, <c>0x1E</c>).</summary>
public sealed class DwgPolygonMeshData
{
    /// <summary>Raw DXF 70 flags; for example 1: closed in the M direction, 4: smoothed, 32: closed in the N direction.</summary>
    public int Flags { get; init; }

    /// <summary>Raw DXF 75 smoothing type; 0 when the mesh is not smoothed.</summary>
    public int CurveType { get; init; }

    /// <summary>Number of vertices in the M direction, before smoothing.</summary>
    public int MVertexCount { get; init; }

    /// <summary>Number of vertices in the N direction, before smoothing.</summary>
    public int NVertexCount { get; init; }

    /// <summary>Number of vertices of the smoothed surface in the M direction.</summary>
    public int MDensity { get; init; }

    /// <summary>Number of vertices of the smoothed surface in the N direction.</summary>
    public int NDensity { get; init; }

    /// <summary>
    /// All stored vertices in stored order, in world coordinates and drawing units. A smoothed mesh stores its control
    /// points as well as the points of the surface; <see cref="VertexFlags"/> tells them apart.
    /// </summary>
    public IReadOnlyList<DwgPoint3D> Vertices { get; init; } = [];

    /// <summary>Raw DXF 70 flags of each vertex; for example 8: surface point, 16: control point, 64: mesh vertex.</summary>
    public IReadOnlyList<byte> VertexFlags { get; init; } = [];
}
