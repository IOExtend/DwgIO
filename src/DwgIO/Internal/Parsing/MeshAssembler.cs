using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>Builds the data of a polyface or polygon mesh from its header and the records it owns.</summary>
internal static class MeshAssembler
{
    private const ushort MeshVertex = 0x0C;
    private const ushort PolyfaceVertex = 0x0D;
    private const ushort PolyfaceFace = 0x0E;
    private const ushort PolyfaceMesh = 0x1D;

    /// <summary>
    /// Sets <see cref="DwgEntity.PolyfaceMesh"/> or <see cref="DwgEntity.PolygonMesh"/>. Returns false and leaves both
    /// null when a reference is missing, repeated, foreign or of another type, or a face uses a vertex that does not exist.
    /// </summary>
    /// <param name="mesh">A decoded POLYLINE_PFACE or POLYLINE_MESH.</param>
    /// <param name="references">Its stored references.</param>
    /// <param name="records">The mesh vertices and faces of the drawing by handle.</param>
    /// <param name="seqEndsByHandle">Owners of the SEQEND records by handle.</param>
    public static bool TryAssemble(
        DwgEntity mesh,
        EntityDecoder.OwnedVertexList references,
        IReadOnlyDictionary<ulong, EntityDecoder.MeshRecord> records,
        IReadOnlyDictionary<ulong, ulong?> seqEndsByHandle)
    {
        if (references.Failed || references.Handles is not { } handles || mesh.MeshFields is not { } fields
            || !DwgDocument.AreOwnedReferencesConsistent(
                mesh.Handle, handles, references.Terminator, records, record => record.Owner, seqEndsByHandle))
        {
            return false;
        }

        return mesh.TypeCode == PolyfaceMesh
            ? TryAssemblePolyface(mesh, fields, handles, records)
            : TryAssemblePolygon(mesh, fields, handles, records);
    }

    private static bool TryAssemblePolyface(DwgEntity mesh, short[] fields, ulong[] handles,
        IReadOnlyDictionary<ulong, EntityDecoder.MeshRecord> records)
    {
        var vertices = new List<DwgPoint3D>();
        var faces = new List<DwgPolyfaceFace>();
        foreach (ulong handle in handles)
        {
            var record = records[handle];
            if (record.TypeCode == PolyfaceVertex)
            {
                vertices.Add(record.Point);
            }
            else if (record is { TypeCode: PolyfaceFace, Face: [var a, var b, var c, var d] })
            {
                faces.Add(new DwgPolyfaceFace(a, b, c, d));
            }
            else
            {
                return false;
            }
        }

        bool IsVertex(short index) => Math.Abs((int)index) <= vertices.Count;
        if (!faces.TrueForAll(f => IsVertex(f.Vertex1) && IsVertex(f.Vertex2) && IsVertex(f.Vertex3) && IsVertex(f.Vertex4)))
        {
            return false;
        }

        mesh.PolyfaceMesh = new DwgPolyfaceMeshData
        {
            DeclaredVertexCount = (ushort)fields[0],
            DeclaredFaceCount = (ushort)fields[1],
            Vertices = vertices.AsReadOnly(),
            Faces = faces.AsReadOnly(),
        };
        return true;
    }

    private static bool TryAssemblePolygon(DwgEntity mesh, short[] fields, ulong[] handles,
        IReadOnlyDictionary<ulong, EntityDecoder.MeshRecord> records)
    {
        int meshFlags = (ushort)fields[0];
        int curveType = (ushort)fields[1];
        int m = (ushort)fields[2];
        int n = (ushort)fields[3];
        // A smoothed grid stores control points as well as surface vertices, so only an unsmoothed grid
        // must hold exactly one vertex per grid position.
        if (curveType == 0 && (meshFlags & 4) == 0 && handles.Length != (long)m * n)
        {
            return false;
        }

        var vertices = new DwgPoint3D[handles.Length];
        var flags = new byte[handles.Length];
        for (int i = 0; i < handles.Length; i++)
        {
            var record = records[handles[i]];
            if (record.TypeCode != MeshVertex)
            {
                return false;
            }

            vertices[i] = record.Point;
            flags[i] = record.Flags;
        }

        mesh.PolygonMesh = new DwgPolygonMeshData
        {
            Flags = (ushort)fields[0],
            CurveType = (ushort)fields[1],
            MVertexCount = (ushort)fields[2],
            NVertexCount = (ushort)fields[3],
            MDensity = (ushort)fields[4],
            NDensity = (ushort)fields[5],
            Vertices = Array.AsReadOnly(vertices),
            VertexFlags = Array.AsReadOnly(flags),
        };
        return true;
    }
}
