namespace DwgIO.Model;

/// <summary>
/// One face of a polyface mesh. An index is 1-based into <see cref="DwgPolyfaceMeshData.Vertices"/>; 0 means unused.
/// A negative index names the same vertex and marks the edge that starts there as invisible.
/// </summary>
/// <param name="Vertex1">First vertex index.</param>
/// <param name="Vertex2">Second vertex index.</param>
/// <param name="Vertex3">Third vertex index.</param>
/// <param name="Vertex4">Fourth vertex index.</param>
public readonly record struct DwgPolyfaceFace(short Vertex1, short Vertex2, short Vertex3, short Vertex4);

/// <summary>The complete vertices and faces of a polyface mesh (<c>POLYLINE_PFACE</c>, <c>0x1D</c>).</summary>
public sealed class DwgPolyfaceMeshData
{
    /// <summary>Vertex count stored in the header; it can differ from the number of <see cref="Vertices"/>.</summary>
    public int DeclaredVertexCount { get; init; }

    /// <summary>Face count stored in the header; it can differ from the number of <see cref="Faces"/>.</summary>
    public int DeclaredFaceCount { get; init; }

    /// <summary>Vertices in stored order, in world coordinates and drawing units.</summary>
    public IReadOnlyList<DwgPoint3D> Vertices { get; init; } = [];

    /// <summary>Faces in stored order.</summary>
    public IReadOnlyList<DwgPolyfaceFace> Faces { get; init; } = [];
}
