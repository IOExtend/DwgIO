using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Decodes entity records: the common entity preamble followed by the
/// type-specific body for LINE, CIRCLE, ARC, POINT, LWPOLYLINE, ELLIPSE, SOLID, TRACE, 3DFACE, RAY and XLINE;
/// other entity codes are reported by name only.
/// </summary>
internal static class EntityDecoder
{
    private const int MaxPolylineVertices = 1_000_000;

    /// <summary>Name for a fixed type code, via <see cref="DwgObjectTypes.Name"/>.</summary>
    public static string TypeName(ushort typeCode) => DwgObjectTypes.Name(typeCode);

    /// <summary>Tells whether a record of this code is a drawable entity; see <see cref="DwgObjectTypes.IsEntity"/>.</summary>
    public static bool IsEntityCode(ushort typeCode) => DwgObjectTypes.IsEntity(typeCode);

    /// <summary>
    /// Decodes an entity from the record payload (starting right after the size prefix).
    /// Returns null when the record is not an entity.
    /// </summary>
    public static DwgEntity? Decode(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        bool forceEntity = false,
        IReadOnlyDictionary<ulong, DwgLayerInfo>? layersByHandle = null,
        ushort codepage = 30)
    {
        if (!forceEntity && !IsEntityCode(info.TypeCode))
        {
            return null;
        }

        var reader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
        ulong handleStreamBits = year >= 2010 ? reader.ReadVarUInt() : 0UL;

        reader.ReadObjectType(year >= 2010);
        reader.ReadHandle();

        SkipExtendedData(reader);
        if (reader.ReadBit())
        {
            ulong graphicsSize = year >= 2010 ? reader.ReadPackedLong() : reader.ReadRawUInt32();
            if (graphicsSize > 64 * 1024 * 1024)
            {
                throw new DwgException($"Entity {info.Handle:X}: graphics block of {graphicsSize} bytes exceeds the sanity cap.");
            }

            reader.SkipBytes((int)graphicsSize);
        }

        uint entityMode = reader.ReadTwoBits();
        bool isModelSpace = entityMode == 2;
        uint reactorCount = reader.ReadPackedInt(); // reactor count
        bool noXdic = reader.ReadBit(); // no extension dictionary flag (R2004+)
        if (year >= 2013)
        {
            reader.ReadBit(); // has AcDs binary data
        }

        uint colorValue = reader.ReadPackedShort();
        int colorIndex = (int)(colorValue & 0x1FF);
        uint colorFlags = colorValue >> 8;
        uint? trueColorRgb = null;
        if ((colorFlags & 0x40) == 0 && (colorFlags & 0x80) != 0)
        {
            trueColorRgb = reader.ReadPackedInt() & 0x00FFFFFF;
        }

        if ((colorFlags & 0x20) != 0)
        {
            reader.ReadPackedInt(); // transparency
        }

        RecordStringStream? strings = null;
        RecordStringStream GetStrings() =>
            strings ??= RecordStringStream.Open(info, stream, year, codepage, handleStreamBits, reader.PositionBit, info.TypeName);

        if ((colorFlags & 0x41) == 0x41)
        {
            _ = GetStrings().Read(reader, info.TypeName, year);
        }

        if ((colorFlags & 0x42) == 0x42)
        {
            _ = GetStrings().Read(reader, info.TypeName, year);
        }

        double lineTypeScale = reader.ReadPackedDouble();
        reader.ReadTwoBits(); // linetype flags
        reader.ReadTwoBits(); // plot-style flags (R2000+)
        reader.ReadTwoBits(); // material flag (R2007+)
        reader.ReadRawByte(); // shadow flags (R2007+)
        if (year >= 2010)
        {
            reader.ReadBit(); // full visual style
            reader.ReadBit(); // face visual style
            reader.ReadBit(); // edge visual style
        }

        reader.ReadPackedShort(); // invisibility
        reader.ReadRawByte(); // lineweight (R2000+)

        (DwgEntityKind kind, double[]? geometry, string? text)? body = info.TypeCode switch
        {
            0x01 => DecodeText(reader, GetStrings(), year),
            0x11 => WithNoText(DecodeArc(reader)),
            0x12 => WithNoText(DecodeCircle(reader)),
            0x13 => WithNoText(DecodeLine(reader)),
            0x1B => WithNoText(DecodePoint(reader)),
            0x1C => WithNoText(DecodeFace3d(reader)),
            0x1F or 0x20 => WithNoText(DecodeSolidOrTrace(reader)),
            0x23 => WithNoText(DecodeEllipse(reader)),
            0x28 or 0x29 => WithNoText(DecodeRayOrXLine(reader, info.TypeCode == 0x28 ? DwgEntityKind.Ray : DwgEntityKind.XLine)),
            0x2C => DecodeMText(reader, GetStrings(), year),
            0x4D => WithNoText(DecodeLwPolyline(reader, year)),
            _ => null,
        };

        ulong? layerHandle = TryReadLayerHandle(
            reader,
            info,
            year,
            handleStreamBits,
            entityMode,
            reactorCount,
            noXdic,
            bodyDecoded: body is not null);
        DwgLayerInfo? layer = layerHandle is ulong lh && layersByHandle is not null && layersByHandle.TryGetValue(lh, out var resolved)
            ? resolved
            : null;

        return new DwgEntity
        {
            Handle = info.Handle,
            TypeCode = info.TypeCode,
            TypeName = info.TypeName,
            Kind = body?.kind ?? DwgEntityKind.Unknown,
            Geometry = body?.geometry,
            Text = body?.text,
            ColorIndex = colorIndex,
            TrueColorRgb = trueColorRgb,
            LineTypeScale = lineTypeScale,
            IsModelSpace = isModelSpace,
            LayerHandle = layerHandle,
            LayerName = layer?.Name,
            LayerColorIndex = layer?.ColorIndex,
            LayerTrueColorRgb = layer?.TrueColorRgb,
        };
    }

    private static (DwgEntityKind kind, double[]? geometry, string? text) WithNoText((DwgEntityKind kind, double[] geometry) item) =>
        (item.kind, item.geometry, null);

    private static ulong? TryReadLayerHandle(
        BitReaderMsb reader,
        DwgObjectInfo info,
        int year,
        ulong handleStreamBits,
        uint entityMode,
        uint reactorCount,
        bool noXdic,
        bool bodyDecoded)
    {
        if (year >= 2010)
        {
            if (handleStreamBits == 0 || handleStreamBits > (ulong)info.BitsLength * 8)
            {
                return null;
            }

            int handleStartBit = info.BitsLength * 8 - (int)handleStreamBits;
            if (handleStartBit < 0 || handleStartBit >= info.BitsLength * 8)
            {
                return null;
            }

            reader.SeekBit(handleStartBit);
        }
        else if (year >= 2007 || !bodyDecoded)
        {
            return null;
        }

        try
        {
            if (entityMode == 0)
            {
                if (reader.RemainingBits < 8)
                {
                    return null;
                }

                _ = reader.ReadHandle(); // Owner
            }

            for (uint i = 0; i < reactorCount && i < 65535; i++)
            {
                if (reader.RemainingBits < 8)
                {
                    return null;
                }

                _ = reader.ReadHandle();
            }

            if (!noXdic)
            {
                if (reader.RemainingBits < 8)
                {
                    return null;
                }

                _ = reader.ReadHandle(); // XdicObj
            }

            if (reader.RemainingBits < 8)
            {
                return null;
            }

            ulong resolved = reader.ReadHandle().ResolveTarget(info.Handle);
            return resolved == 0 ? null : resolved;
        }
        catch (DwgException)
        {
            return null;
        }
    }

    internal static void SkipExtendedData(BitReaderMsb reader)
    {
        for (int i = 0; i < 256; i++)
        {
            uint size = reader.ReadPackedShort();
            if (size == 0)
            {
                return;
            }

            reader.ReadHandle();
            for (uint j = 0; j < size; j++)
            {
                reader.ReadRawByte();
            }
        }

        throw new DwgException("Extended data loop exceeded 256 iterations; payload is malformed.");
    }

    private static (DwgEntityKind, double[], string) DecodeText(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        byte dataFlags = reader.ReadRawByte();
        double elevation = (dataFlags & 0x01) == 0 ? reader.ReadRawDouble() : 0.0;
        double insX = reader.ReadRawDouble();
        double insY = reader.ReadRawDouble();
        bool hasAlign = (dataFlags & 0x02) == 0;
        double alignX = hasAlign ? reader.ReadDoubleWithDefault(insX) : insX;
        double alignY = hasAlign ? reader.ReadDoubleWithDefault(insY) : insY;

        _ = ReadExtrusion(reader);
        _ = ReadThickness(reader);
        double oblique = (dataFlags & 0x04) == 0 ? reader.ReadRawDouble() : 0.0;
        double rotation = (dataFlags & 0x08) == 0 ? reader.ReadRawDouble() : 0.0;
        double height = reader.ReadRawDouble();
        double widthFactor = (dataFlags & 0x10) == 0 ? reader.ReadRawDouble() : 1.0;

        string text = strings.Read(reader, "TEXT", year);

        if ((dataFlags & 0x20) == 0)
        {
            _ = reader.ReadPackedShort(); // generation
        }

        short horizAlign = (dataFlags & 0x40) == 0 ? (short)reader.ReadPackedShort() : (short)0;
        short vertAlign = (dataFlags & 0x80) == 0 ? (short)reader.ReadPackedShort() : (short)0;

        // When alignment is specified (neither Left/Baseline nor Aligned/Fit), AutoCAD anchors at alignmentPt.
        bool useAlign = hasAlign && (horizAlign != 0 || vertAlign != 0) && horizAlign is not (3 or 5);
        double x = useAlign ? alignX : insX;
        double y = useAlign ? alignY : insY;

        return (DwgEntityKind.Text, [x, y, elevation, height, rotation, widthFactor, oblique, horizAlign, vertAlign], text);
    }

    private static (DwgEntityKind, double[], string) DecodeMText(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();

        _ = reader.ReadPackedDouble();
        _ = reader.ReadPackedDouble();
        _ = reader.ReadPackedDouble(); // 3BD extrusion

        double xAxisX = reader.ReadPackedDouble();
        double xAxisY = reader.ReadPackedDouble();
        _ = reader.ReadPackedDouble(); // 3BD XAxisDir

        double rectWidth = reader.ReadPackedDouble();
        if (year >= 2007)
        {
            _ = reader.ReadPackedDouble(); // RectHeight
        }

        double textHeight = reader.ReadPackedDouble();
        uint attachment = reader.ReadPackedShort();
        _ = reader.ReadPackedShort(); // DrawingDir
        _ = reader.ReadPackedDouble(); // ExtentsHeight
        _ = reader.ReadPackedDouble(); // ExtentsWidth

        string text = strings.Read(reader, "MTEXT", year);

        _ = reader.ReadPackedShort(); // LinespacingStyle
        _ = reader.ReadPackedDouble(); // LinespacingFactor
        _ = reader.ReadBit(); // Unknown
        if (year >= 2004)
        {
            uint bgFlags = reader.ReadPackedInt();
            if ((bgFlags & 0x01) != 0)
            {
                _ = reader.ReadPackedDouble(); // BackgroundScaleFactor
                _ = reader.ReadPackedShort();
                _ = reader.ReadPackedInt();
                _ = reader.ReadRawByte();
                if ((bgFlags & 0x02) == 0)
                {
                    _ = reader.ReadPackedInt();
                }
            }
        }

        double rotation = Math.Atan2(xAxisY, xAxisX);
        return (DwgEntityKind.MText, [x, y, z, textHeight, rotation, rectWidth, attachment], text);
    }

    private static double ReadThickness(BitReaderMsb reader) => reader.ReadBit() ? 0.0 : reader.ReadPackedDouble();

    private static double[] ReadExtrusion(BitReaderMsb reader)
    {
        if (reader.ReadBit())
        {
            return [0.0, 0.0, 1.0];
        }

        return [reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble()];
    }

    private static (DwgEntityKind, double[]) DecodeLine(BitReaderMsb reader)
    {
        bool zIsZero = reader.ReadBit();
        double x1 = reader.ReadRawDouble();
        double x2 = reader.ReadDoubleWithDefault(x1);
        double y1 = reader.ReadRawDouble();
        double y2 = reader.ReadDoubleWithDefault(y1);
        double z1 = 0.0;
        double z2 = 0.0;
        if (!zIsZero)
        {
            z1 = reader.ReadRawDouble();
            z2 = reader.ReadDoubleWithDefault(z1);
        }

        ReadThickness(reader);
        ReadExtrusion(reader);
        return (DwgEntityKind.Line, [x1, y1, z1, x2, y2, z2]);
    }

    private static (DwgEntityKind, double[]) DecodeCircle(BitReaderMsb reader)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double radius = reader.ReadPackedDouble();
        ReadThickness(reader);
        ReadExtrusion(reader);
        return (DwgEntityKind.Circle, [cx, cy, cz, radius]);
    }

    private static (DwgEntityKind, double[]) DecodeArc(BitReaderMsb reader)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double radius = reader.ReadPackedDouble();
        ReadThickness(reader);
        ReadExtrusion(reader);
        double startAngle = reader.ReadPackedDouble();
        double endAngle = reader.ReadPackedDouble();
        return (DwgEntityKind.Arc, [cx, cy, cz, radius, startAngle, endAngle]);
    }

    private static (DwgEntityKind, double[]) DecodePoint(BitReaderMsb reader)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();
        ReadThickness(reader);
        ReadExtrusion(reader);
        reader.ReadPackedDouble();
        return (DwgEntityKind.Point, [x, y, z]);
    }

    private static (DwgEntityKind, double[]) DecodeEllipse(BitReaderMsb reader)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double mx = reader.ReadPackedDouble();
        double my = reader.ReadPackedDouble();
        double mz = reader.ReadPackedDouble();
        double nx = reader.ReadPackedDouble();
        double ny = reader.ReadPackedDouble();
        double nz = reader.ReadPackedDouble();
        double ratio = reader.ReadPackedDouble();
        double startAngle = reader.ReadPackedDouble();
        double endAngle = reader.ReadPackedDouble();
        return (DwgEntityKind.Ellipse, [cx, cy, cz, mx, my, mz, ratio, startAngle, endAngle, nx, ny, nz]);
    }

    private static (DwgEntityKind, double[]) DecodeRayOrXLine(BitReaderMsb reader, DwgEntityKind kind)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();
        double dx = reader.ReadPackedDouble();
        double dy = reader.ReadPackedDouble();
        double dz = reader.ReadPackedDouble();
        return (kind, [x, y, z, dx, dy, dz]);
    }

    private static (DwgEntityKind, double[]) DecodeSolidOrTrace(BitReaderMsb reader)
    {
        ReadThickness(reader);
        double elevation = reader.ReadPackedDouble();
        double x1 = reader.ReadRawDouble();
        double y1 = reader.ReadRawDouble();
        double x2 = reader.ReadRawDouble();
        double y2 = reader.ReadRawDouble();
        double x3 = reader.ReadRawDouble();
        double y3 = reader.ReadRawDouble();
        double x4 = reader.ReadRawDouble();
        double y4 = reader.ReadRawDouble();
        ReadExtrusion(reader);
        return (DwgEntityKind.Solid, [x1, y1, elevation, x2, y2, elevation, x3, y3, elevation, x4, y4, elevation]);
    }

    private static (DwgEntityKind, double[]) DecodeFace3d(BitReaderMsb reader)
    {
        bool hasNoFlags = reader.ReadBit();
        bool zIsZero = reader.ReadBit();
        double x1 = reader.ReadRawDouble();
        double y1 = reader.ReadRawDouble();
        double z1 = zIsZero ? 0.0 : reader.ReadRawDouble();
        double x2 = reader.ReadDoubleWithDefault(x1);
        double y2 = reader.ReadDoubleWithDefault(y1);
        double z2 = zIsZero ? 0.0 : reader.ReadDoubleWithDefault(z1);
        double x3 = reader.ReadDoubleWithDefault(x2);
        double y3 = reader.ReadDoubleWithDefault(y2);
        double z3 = zIsZero ? 0.0 : reader.ReadDoubleWithDefault(z2);
        double x4 = reader.ReadDoubleWithDefault(x3);
        double y4 = reader.ReadDoubleWithDefault(y3);
        double z4 = zIsZero ? 0.0 : reader.ReadDoubleWithDefault(z3);
        if (!hasNoFlags)
        {
            reader.ReadPackedShort(); // invisible edge flags
        }

        return (DwgEntityKind.Face3d, [x1, y1, z1, x2, y2, z2, x3, y3, z3, x4, y4, z4]);
    }

    private static (DwgEntityKind, double[]) DecodeLwPolyline(BitReaderMsb reader, int year)
    {
        uint flags = reader.ReadPackedShort();
        if ((flags & 0x04) != 0)
        {
            reader.ReadPackedDouble(); // constant width
        }

        double elevation = (flags & 0x08) != 0 ? reader.ReadPackedDouble() : 0.0;
        if ((flags & 0x02) != 0)
        {
            reader.ReadPackedDouble(); // thickness
        }

        if ((flags & 0x01) != 0)
        {
            reader.ReadPackedDouble();
            reader.ReadPackedDouble();
            reader.ReadPackedDouble(); // extrusion
        }

        uint pointCount = reader.ReadPackedInt();
        uint bulgeCount = (flags & 0x10) != 0 ? reader.ReadPackedInt() : 0;
        uint vertexIdCount = (flags & 0x400) != 0 && year >= 2010 ? reader.ReadPackedInt() : 0;
        uint widthCount = (flags & 0x20) != 0 ? reader.ReadPackedInt() : 0;

        if (pointCount > MaxPolylineVertices || bulgeCount > MaxPolylineVertices ||
            vertexIdCount > MaxPolylineVertices || widthCount > MaxPolylineVertices)
        {
            throw new DwgException($"LWPOLYLINE vertex count ({pointCount}) exceeds safety cap.");
        }

        var xs = new double[pointCount];
        var ys = new double[pointCount];
        for (int i = 0; i < (int)pointCount; i++)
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
        for (int i = 0; i < (int)bulgeCount; i++)
        {
            double bulge = reader.ReadPackedDouble();
            if (i < bulges.Length)
            {
                bulges[i] = bulge;
            }
        }

        bool isClosed = (flags & 0x200) != 0;
        var payload = new double[2 + (int)pointCount * 3];
        payload[0] = isClosed ? 1.0 : 0.0;
        payload[1] = elevation;
        for (int i = 0; i < (int)pointCount; i++)
        {
            int offset = 2 + i * 3;
            payload[offset] = xs[i];
            payload[offset + 1] = ys[i];
            payload[offset + 2] = bulges[i];
        }

        return (DwgEntityKind.Polyline, payload);
    }
}
