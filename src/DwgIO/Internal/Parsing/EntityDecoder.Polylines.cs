using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// LWPOLYLINE, POLYLINE and VERTEX bodies.
internal static partial class EntityDecoder
{
    internal static (DwgEntityKind, double[]) DecodeLwPolyline(BitReaderMsb reader, int year, int dataEndBit,
        Action<string>? report, out DwgPoint3D? extrusion, out DwgLwPolylineAppearance? appearance,
        Func<int>? typedBodyEnd = null)
    {
        uint flags = reader.ReadPackedShort();
        double constantWidth = (flags & 0x04) != 0 ? reader.ReadPackedDouble() : 0;
        double elevation = (flags & 0x08) != 0 ? reader.ReadPackedDouble() : 0.0;
        double thickness = (flags & 0x02) != 0 ? reader.ReadPackedDouble() : 0;

        extrusion = (flags & 0x01) != 0 ? ReadPackedPoint3d(reader) : null;

        int pointCount = ReadCount(reader, "LWPOLYLINE vertex", minBitsPerItem: 4, MaxPolylineVertices, dataEndBit);
        // A reserved bulge-count tag has no payload, so the vertex positions stay aligned, but the
        // bulge, identifier and width bytes that follow cannot be located.
        int bulgeCount = 0;
        bool bulgeCountReadable = true;
        if ((flags & 0x10) != 0)
        {
            bulgeCountReadable = TryReadPackedCount(reader, out uint storedBulgeCount);
            if (bulgeCountReadable)
            {
                bulgeCount = CheckCount(reader, storedBulgeCount, "LWPOLYLINE bulge", minBitsPerItem: 2,
                    MaxPolylineVertices, dataEndBit);
            }
        }
        // The widths are optional: a count that does not fit costs the widths, not the centerline.
        uint vertexIdCount = (flags & 0x400) != 0 && year >= 2010 ? reader.ReadPackedInt() : 0;
        uint widthCount = (flags & 0x20) != 0 ? reader.ReadPackedInt() : 0;

        if (vertexIdCount > MaxPolylineVertices || widthCount > MaxPolylineVertices)
        {
            throw new DwgException($"LWPOLYLINE vertex identifier or width count ({Math.Max(vertexIdCount, widthCount)}) exceeds safety cap.");
        }

        var xs = new double[pointCount];
        var ys = new double[pointCount];
        for (int i = 0; i < pointCount; i++)
        {
            if (i == 0)
            {
                xs[0] = reader.ReadRawDouble();
                ys[0] = reader.ReadRawDouble();
            }
            else
            {
                xs[i] = reader.ReadDoubleWithDefault(xs[i - 1]);
                ys[i] = reader.ReadDoubleWithDefault(ys[i - 1]);
            }
        }

        var bulges = new double[pointCount];
        for (int i = 0; i < bulgeCount; i++)
        {
            double bulge = reader.ReadPackedDouble();
            if (i < bulges.Length)
            {
                bulges[i] = bulge;
            }
        }

        EnsureWithinBody(reader, dataEndBit, "LWPOLYLINE vertex data");
        if (!bulgeCountReadable)
        {
            report?.Invoke("LWPOLYLINE bulge count uses a reserved encoding; bulges, vertex identifiers and widths are not read");
        }
        else if (bulgeCount != 0 && bulgeCount != pointCount)
        {
            report?.Invoke($"LWPOLYLINE stores {bulgeCount} bulges for {pointCount} vertices");
        }

        // Vertex identifiers follow the bulges, then come start/end width pairs. The DXF
        // writer needs the full width array to keep each pair attached to its own vertex.
        DwgPoint2D[]? widths = null;
        int[]? vertexIds = null;
        bool readWidths = bulgeCountReadable && widthCount != 0 && widthCount == pointCount;
        if (bulgeCountReadable && (readWidths || (vertexIdCount != 0 && vertexIdCount == pointCount)))
        {
            widths = TryReadLwPolylineData(reader, (int)vertexIdCount, pointCount, dataEndBit, readWidths,
                widthTailAdvertised: widthCount != 0, out vertexIds, typedBodyEnd, out int bodyEndDelta);
            if (bodyEndDelta > 0)
            {
                report?.Invoke($"LWPOLYLINE leaves {bodyEndDelta} unread bits after its vertex identifiers and width pairs; neither array was published");
            }
            else if (bodyEndDelta < 0)
            {
                report?.Invoke($"LWPOLYLINE vertex identifiers and width pairs run {-bodyEndDelta} bits past the body end; neither array was published");
            }
        }

        if (vertexIdCount != 0 && vertexIds is null)
            report?.Invoke("LWPOLYLINE vertex identifiers are incomplete, invalid or do not match the vertex count");

        if (widthCount != 0 && widths is null)
        {
            report?.Invoke(widthCount == pointCount
                ? "LWPOLYLINE vertex widths could not be read"
                : $"LWPOLYLINE stores {widthCount} width pairs for {pointCount} vertices");
        }

        // Do not substitute a constant width for a width array that was not decoded.
        if (widthCount != 0 && widths is null)
            constantWidth = 0;
        bool linetypeGeneration = (flags & 0x100) != 0;
        appearance = constantWidth != 0 || thickness != 0 || widths is not null || linetypeGeneration || vertexIds is not null
            ? new(constantWidth, thickness, widths, linetypeGeneration, vertexIds) : null;

        bool isClosed = (flags & 0x200) != 0;
        var payload = new double[2 + pointCount * 3];
        payload[0] = isClosed ? 1.0 : 0.0;
        payload[1] = elevation;
        for (int i = 0; i < pointCount; i++)
        {
            int offset = 2 + i * 3;
            payload[offset] = xs[i];
            payload[offset + 1] = ys[i];
            payload[offset + 2] = bulges[i];
        }

        return (DwgEntityKind.Polyline, payload);
    }

    // Reads a packed count like ReadPackedInt, but reports reserved tag 11 instead of returning zero.
    private static bool TryReadPackedCount(BitReaderMsb reader, out uint count)
    {
        uint tag = reader.ReadTwoBits();
        count = tag switch
        {
            0 => reader.ReadRawUInt32(),
            1 => (uint)reader.ReadBits(8),
            _ => 0,
        };
        return tag != 3;
    }

    // The owned count of a polyline or mesh header. Reserved tag 11 is not a stored zero: it yields a count
    // above the cap, so the header names no records.
    private static uint ReadOwnedCount(BitReaderMsb reader) =>
        TryReadPackedCount(reader, out uint count) ? count : uint.MaxValue;

    private static DwgPoint2D[]? TryReadLwPolylineData(BitReaderMsb reader, int vertexIdCount, int pointCount,
        int dataEndBit, bool readWidths, bool widthTailAdvertised, out int[]? vertexIds, Func<int>? typedBodyEnd,
        out int bodyEndDelta)
    {
        vertexIds = null;
        bodyEndDelta = 0;
        try
        {
            // The handle boundary includes the string area and its marker. Direct body
            // callers already pass the typed end. Never infer IDs from payload padding.
            // A complete record must end exactly at the typed body end; null means it is unknown.
            int? exactBodyEnd = null;
            if (vertexIdCount > 0)
            {
                dataEndBit = typedBodyEnd?.Invoke() ?? dataEndBit;
                reader.LimitTo(dataEndBit);
                exactBodyEnd = dataEndBit;
            }
            else if (readWidths && typedBodyEnd?.Invoke() is int typedEnd && typedEnd >= 0)
            {
                exactBodyEnd = typedEnd;
            }
            if (dataEndBit - reader.PositionBit < 2 * vertexIdCount)
            {
                return null;
            }

            // Consume mismatched counts to reach the widths, but never guess which vertices they identify.
            var ids = vertexIdCount > 0 && vertexIdCount == pointCount ? new int[pointCount] : null;
            for (int i = 0; i < vertexIdCount; i++)
            {
                // BL has a signed full-width form. Reserved tag 11 is not a stored zero.
                uint tag = reader.ReadTwoBits();
                if (tag == 3) ids = null;
                int id = tag switch
                {
                    0 => unchecked((int)reader.ReadRawUInt32()),
                    1 => reader.ReadRawByte(),
                    _ => 0,
                };
                if (ids is not null) ids[i] = id;
                if (reader.PositionBit > dataEndBit)
                {
                    return null;
                }
            }

            // Identifiers are published only after the whole tail is read up to the typed body end.
            // A width array that fails or is not read leaves their start unverified: a wrong bulge
            // count moves it.
            if (!readWidths)
            {
                if (!widthTailAdvertised && reader.PositionBit == dataEndBit)
                {
                    vertexIds = ids;
                }

                return null;
            }

            var widths = new DwgPoint2D[pointCount];
            for (int i = 0; i < widths.Length; i++)
            {
                double startWidth = reader.ReadPackedDouble();
                double endWidth = reader.ReadPackedDouble();
                if (reader.PositionBit > dataEndBit)
                {
                    return null;
                }

                widths[i] = new(startWidth, endWidth);
            }

            // Identifiers and widths are published only when they account for the whole typed body.
            // Otherwise the bits belong to a layout this reader does not understand; keep the centerline.
            if (exactBodyEnd is int end && reader.PositionBit != end)
            {
                bodyEndDelta = end - reader.PositionBit;
                return null;
            }

            vertexIds = ids;
            return widths;
        }
        catch (DwgException)
        {
            // A truncated vertex-ID or width array must not discard the already decoded centerline.
            return null;
        }
    }

    private static (DwgEntityKind, double[]) DecodePolyline2d(BitReaderMsb reader, int year, int dataEndBit,
        out DwgPoint3D? extrusion, out double thickness, out DwgPoint2D? defaultWidths,
        out uint? storedFlags, out uint? curveType, out uint ownedVertexCount, out bool ownedVertexCountComplete)
    {
        uint flags = reader.ReadPackedShort();
        storedFlags = flags;
        curveType = reader.ReadPackedShort();
        double startWidth = reader.ReadPackedDouble();
        double endWidth = reader.ReadPackedDouble();
        defaultWidths = startWidth == 0 && endWidth == 0 ? null : new DwgPoint2D(startWidth, endWidth);
        thickness = ReadThickness(reader, year);
        double elevation = reader.ReadPackedDouble();
        var normal = ReadExtrusion(reader, year);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        ownedVertexCount = 0;
        ownedVertexCountComplete = true;
        if (year >= 2004)
        {
            ownedVertexCount = ReadOwnedCount(reader);
            // From R2007 the last bit before the handle stream is the strings flag, which is not part of the count.
            // A polyline has no text, so that flag must be clear. The count is certified only when it ends exactly
            // at the typed body end: an extra bit or a borrowed flag means the layout is not one this reader knows.
            int typedBodyEnd = year >= 2007 ? dataEndBit - 1 : dataEndBit;
            bool clearFraming = reader.PositionBit == typedBodyEnd && (year < 2007 || !reader.ReadBit());
            if (!clearFraming)
            {
                // Keep record order as the fallback.
                ownedVertexCount = 0;
                ownedVertexCountComplete = false;
            }
        }

        return (DwgEntityKind.Polyline, [(flags & 1) != 0 ? 1.0 : 0.0, elevation]);
    }

    private static (DwgEntityKind, double[]) DecodeVertex2d(BitReaderMsb reader, int year, int dataEndBit,
        out DwgPoint2D? widths, out byte? flags, out int? vertexId, bool handleStreamUnreadable, Action<string>? report)
    {
        void EnsureWithinBody()
        {
            if (reader.PositionBit > dataEndBit)
            {
                throw new DwgException("VERTEX_2D body crosses the handle stream boundary.");
            }
        }

        flags = reader.ReadRawByte();
        EnsureWithinBody();
        double x = reader.ReadPackedDouble();
        EnsureWithinBody();
        double y = reader.ReadPackedDouble();
        EnsureWithinBody();
        double z = reader.ReadPackedDouble();
        EnsureWithinBody();
        double startWidth = reader.ReadPackedDouble();
        EnsureWithinBody();
        // A negative first width encodes the same positive value at both ends.
        double endWidth = startWidth < 0 ? -startWidth : reader.ReadPackedDouble();
        EnsureWithinBody();
        widths = new DwgPoint2D(Math.Abs(startWidth), endWidth);

        double bulge = reader.ReadPackedDouble();
        EnsureWithinBody();
        vertexId = null;
        if (year >= 2010)
        {
            vertexId = reader.ReadTwoBits() switch
            {
                0 => unchecked((int)reader.ReadRawUInt32()),
                1 => reader.ReadRawByte(),
                2 => 0,
                _ => null,
            };
            EnsureWithinBody();
        }

        _ = reader.ReadPackedDouble(); // tangent dir
        EnsureWithinBody();
        // VERTEX_2D has no text: only the no-strings bit follows the tangent.
        if (year >= 2010 && (!vertexId.HasValue || handleStreamUnreadable || reader.PositionBit != dataEndBit - 1 || reader.ReadBit()))
        {
            vertexId = null;
            report?.Invoke("VERTEX_2D identifier has a reserved encoding or inconsistent body length");
        }
        return (DwgEntityKind.Vertex, [x, y, z, bulge]);
    }

    private static (DwgEntityKind, double[]) DecodePolyline3d(BitReaderMsb reader, int year, int dataEndBit,
        out uint ownedVertexCount, out bool fitted)
    {
        byte splineFlags = reader.ReadRawByte();
        byte flags = reader.ReadRawByte();
        // The stored curve type bits mark curve-fit (5) and spline-fit (6) paths.
        fitted = (splineFlags & 0x03) != 0;
        ownedVertexCount = year >= 2004 ? ReadOwnedCount(reader) : 0;
        if (year >= 2004 && reader.PositionBit > dataEndBit)
        {
            throw new DwgException("POLYLINE_3D owned vertex count crosses the handle stream boundary.");
        }

        return (DwgEntityKind.Polyline3d, [(flags & 1) != 0 ? 1.0 : 0.0]);
    }

    // VERTEX_MESH and VERTEX_PFACE are stored like VERTEX_3D.
    internal static (DwgEntityKind, double[]) DecodeVertex3d(BitReaderMsb reader, int dataEndBit,
        bool handleStreamUnreadable, out byte roleFlags)
    {
        roleFlags = 0;
        if (handleStreamUnreadable)
        {
            // Without the record's own handle-stream size there is no way to tell where the position ends.
            throw new DwgException("VERTEX_3D handle stream size is missing or larger than the record.");
        }

        roleFlags = reader.ReadRawByte(); // DXF 70 vertex role flags.
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();
        if (reader.PositionBit > dataEndBit)
        {
            throw new DwgException("VERTEX_3D position crosses the handle stream boundary.");
        }

        return (DwgEntityKind.Vertex, [x, y, z, 0.0]);
    }

    internal static (DwgEntityKind, double[]?, string?) DecodePolyfaceMesh(BitReaderMsb reader, int year, int bodyEndBit,
        out short[] meshFields, out uint ownedVertexCount)
    {
        meshFields = ReadShorts(reader, 2); // vertex count, face count
        ownedVertexCount = year >= 2004 ? ReadOwnedCount(reader) : 0;
        EnsureWithinBody(reader, bodyEndBit, "POLYLINE_PFACE header");
        return (DwgEntityKind.PolyfaceMesh, null, null);
    }

    internal static (DwgEntityKind, double[]?, string?) DecodePolygonMesh(BitReaderMsb reader, int year, int bodyEndBit,
        out short[] meshFields, out uint ownedVertexCount)
    {
        meshFields = ReadShorts(reader, 6); // flags, curve type, M and N vertex count, M and N density
        ownedVertexCount = year >= 2004 ? ReadOwnedCount(reader) : 0;
        EnsureWithinBody(reader, bodyEndBit, "POLYLINE_MESH header");
        return (DwgEntityKind.PolygonMesh, null, null);
    }

    internal static (DwgEntityKind, double[]?, string?) DecodePolyfaceFace(BitReaderMsb reader, int bodyEndBit,
        out short[] meshFields)
    {
        meshFields = ReadShorts(reader, 4); // vertex indices
        EnsureWithinBody(reader, bodyEndBit, "VERTEX_PFACE_FACE");
        return (DwgEntityKind.Vertex, null, null);
    }

    private static short[] ReadShorts(BitReaderMsb reader, int count)
    {
        var values = new short[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = (short)reader.ReadPackedShort();
        }

        return values;
    }

    private static void ReadPolylineHandles(HandleStreamReader handles, uint ownedVertexCount,
        bool ownedVertexCountComplete, ref OwnedVertexList ownedVertexList)
    {
        // DWG R2004+: vertex ownership references are in drawing order, then SEQEND.
        // Read and validate them even below the two-vertex rendering minimum.
        if (ownedVertexCountComplete && ownedVertexCount <= MaxPolylineVertices && ownedVertexCount < handles.MaxRemaining)
        {
            ulong[] vertices = ReadTargets(handles, ownedVertexCount);
            ulong terminator = handles.Read().Target;
            if (terminator != 0)
            {
                ownedVertexList = new(vertices, terminator, Failed: false);
            }
        }
    }
}
