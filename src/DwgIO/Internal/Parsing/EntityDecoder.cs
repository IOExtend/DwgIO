using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Decodes entity records: the common entity preamble followed by the
/// type-specific body for LINE, CIRCLE, ARC, POINT, LWPOLYLINE, ELLIPSE, SOLID, TRACE, 3DFACE, RAY and XLINE;
/// other entity codes are reported by name only.
/// </summary>
internal static partial class EntityDecoder
{
    private const int MaxPolylineVertices = 1_000_000;

    /// <summary>Owned vertex references of a POLYLINE, in stored order, with its trailing SEQEND reference.</summary>
    internal readonly record struct OwnedVertexList(ulong[]? Handles, ulong Terminator, bool Failed);

    /// <summary>One stored VERTEX_3D: owner reference, world point and DXF 70 role flags.</summary>
    internal readonly record struct Vertex3d(ulong? Owner, DwgPoint3D Point, byte RoleFlags)
    {
        private const byte FitRoleMask = 1 | 2 | 8 | 16;

        /// <summary>Whether the stored role marks a curve-fit or spline-fit vertex, tangent or frame control point.</summary>
        public bool IsFittedRole => (RoleFlags & FitRoleMask) != 0;
    }

    /// <summary>One stored VERTEX_MESH, VERTEX_PFACE or VERTEX_PFACE_FACE.</summary>
    /// <param name="TypeCode">Object type code.</param>
    /// <param name="Owner">Owner reference, or null when none is stored.</param>
    /// <param name="Point">World point; not set for a face.</param>
    /// <param name="Flags">DXF 70 vertex flags; not set for a face.</param>
    /// <param name="Face">The four vertex indices of a face, otherwise null.</param>
    internal readonly record struct MeshRecord(ushort TypeCode, ulong? Owner, DwgPoint3D Point, byte Flags, short[]? Face);

    /// <summary>
    /// The fields every entity record stores ahead of its own data (ODA 20.4.1).
    /// A field that the drawing's release does not store keeps its default.
    /// </summary>
    internal readonly record struct CommonEntityData(
        uint EntityMode,
        uint ReactorCount,
        bool NoXDictionary,
        int ColorIndex,
        bool HasBookColor,
        uint? TrueColorRgb,
        double LineTypeScale,
        uint LineTypeFlags,
        uint PlotStyleFlags,
        uint MaterialFlags,
        bool HasFullVisualStyle,
        bool HasFaceVisualStyle,
        bool HasEdgeVisualStyle,
        bool IsInvisible,
        short? LineWeight);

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
        => Decode(info, stream, year, out _, out _, forceEntity, layersByHandle, codepage);

    /// <summary>
    /// Decodes an entity and also returns what the document needs to assemble polylines.
    /// </summary>
    /// <param name="info">Inventory entry of the record.</param>
    /// <param name="stream">The decompressed <c>AcDb:AcDbObjects</c> section.</param>
    /// <param name="year">Release year of the drawing.</param>
    /// <param name="ownedVertexList">Vertex references of a POLYLINE.</param>
    /// <param name="ownerReadFailed">Whether the owner reference could not be read.</param>
    /// <param name="forceEntity">Decode the record even when its type code is not a fixed entity code.</param>
    /// <param name="layersByHandle">Layers for resolving the layer reference.</param>
    /// <param name="codepage">Codepage of the inline strings (before R2007).</param>
    /// <param name="report">
    /// Receives a message when optional data could not be read and the entity is returned without it.
    /// Unreadable required data throws <see cref="DwgException"/> instead.
    /// </param>
    internal static DwgEntity? Decode(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        out OwnedVertexList ownedVertexList,
        out bool ownerReadFailed,
        bool forceEntity = false,
        IReadOnlyDictionary<ulong, DwgLayerInfo>? layersByHandle = null,
        ushort codepage = 30,
        Action<string>? report = null)
    {
        ownedVertexList = default;
        ownerReadFailed = false;
        if (!forceEntity && !IsEntityCode(info.TypeCode))
        {
            return null;
        }

        byte[] record = stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
        var reader = new BitReaderMsb(record);
        ulong handleStreamBits = ObjectRecordPreamble.ReadUpToHandle(reader, year, info.BitsLength * 8);
        int objectDataEndBit = info.BitsLength * 8;
        bool handleStreamUnreadable = false;
        if (ObjectRecordPreamble.HasHandleStreamPosition(year))
        {
            if (handleStreamBits > 0 && handleStreamBits <= (ulong)info.BitsLength * 8)
            {
                objectDataEndBit -= (int)handleStreamBits;
            }
            else
            {
                handleStreamUnreadable = true;
            }
        }

        CommonEntityData common = ReadCommonEntityData(reader, year, info.Handle);
        RecordStringStream? strings = null;
        RecordStringStream GetStrings() =>
            strings ??= RecordStringStream.Open(info, stream, year, codepage, handleStreamBits, reader.PositionBit, info.TypeName);

        DwgViewportData? viewportData = null;
        uint frozenViewportLayerCount = 0;
        DwgAttribData? attribData = null;
        uint ownedAttributeCount = 0;
        uint ownedVertexCount = 0;
        bool ownedVertexCountComplete = true;
        DwgDimensionData? dimensionData = null;
        DwgHatchData? hatchData = null;
        DwgLeaderData? leaderData = null;
        DwgMultiLeaderData? multiLeaderData = null;
        DwgPoint3D? polylineExtrusion = null;
        double legacyPolylineThickness = 0;
        DwgPoint2D? polylineDefaultWidths = null;
        DwgPoint2D? legacyVertex2dWidths = null;
        uint? polyline2dFlags = null;
        uint? polyline2dCurveType = null;
        byte? legacyVertex2dFlags = null;
        DwgLwPolylineAppearance? lwPolylineAppearance = null;
        DwgPoint3D? linePointExtrusion = null;
        double linePointThickness = 0;
        double pointRotation = 0;
        DwgPoint3D? circularExtrusion = null;
        double circularThickness = 0;
        DwgPoint3D? solidExtrusion = null;
        double solidThickness = 0;
        DwgPoint3D? textExtrusion = null;
        DwgTextPlacement? textPlacement = null;
        DwgSplineData? splineData = null;
        DwgPoint3D? mtextXAxis = null;
        DwgPoint3D? mtextExtrusion = null;
        DwgMTextLayout? mtextLayout = null;
        byte faceInvisibleEdges = 0;
        bool polyline3dFitted = false;
        byte vertex3dFlags = 0;
        short[]? meshFields = null;
        (DwgEntityKind kind, double[]? geometry, string? text)? body = info.TypeCode switch
        {
            0x01 => DecodeText(reader, GetStrings(), year, out textExtrusion, out textPlacement),
            0x02 => DecodeAttribOrAttDef(reader, GetStrings(), year, isAttDef: false, out attribData, out textExtrusion),
            0x03 => DecodeAttribOrAttDef(reader, GetStrings(), year, isAttDef: true, out attribData, out textExtrusion),
            0x04 => (DwgEntityKind.Block, null, null),
            0x05 => (DwgEntityKind.EndBlk, null, null),
            0x06 => (DwgEntityKind.SeqEnd, null, null),
            0x07 => WithNoText(DecodeInsert(reader, year, isMInsert: false, out ownedAttributeCount)),
            0x08 => WithNoText(DecodeInsert(reader, year, isMInsert: true, out ownedAttributeCount)),
            0x0A => WithNoText(DecodeVertex2d(reader, year, objectDataEndBit, out legacyVertex2dWidths, out legacyVertex2dFlags)),
            0x0B => WithNoText(DecodeVertex3d(reader, objectDataEndBit, handleStreamUnreadable, out vertex3dFlags)),
            0x0C or 0x0D => WithNoText(DecodeVertex3d(reader, objectDataEndBit, handleStreamUnreadable, out vertex3dFlags)),
            0x0E => DecodePolyfaceFace(reader, GetStrings().BodyEndBit, out meshFields),
            0x0F => WithNoText(DecodePolyline2d(reader, year, objectDataEndBit, out polylineExtrusion, out legacyPolylineThickness, out polylineDefaultWidths,
                out polyline2dFlags, out polyline2dCurveType, out ownedVertexCount, out ownedVertexCountComplete)),
            0x10 => WithNoText(DecodePolyline3d(reader, year, objectDataEndBit, out ownedVertexCount, out polyline3dFitted)),
            0x11 => WithNoText(DecodeArc(reader, out circularExtrusion, out circularThickness)),
            0x12 => WithNoText(DecodeCircle(reader, out circularExtrusion, out circularThickness)),
            0x13 => WithNoText(DecodeLine(reader, out linePointExtrusion, out linePointThickness)),
            >= 0x14 and <= 0x1A => DecodeDimension(reader, GetStrings(), (DimensionVariant)info.TypeCode, year, out dimensionData),
            0x1B => WithNoText(DecodePoint(reader, out linePointExtrusion, out linePointThickness, out pointRotation)),
            0x1C => WithNoText(DecodeFace3d(reader, out faceInvisibleEdges)),
            0x1D => DecodePolyfaceMesh(reader, year, GetStrings().BodyEndBit, out meshFields, out ownedVertexCount),
            0x1E => DecodePolygonMesh(reader, year, GetStrings().BodyEndBit, out meshFields, out ownedVertexCount),
            0x1F or 0x20 => WithNoText(DecodeSolidOrTrace(reader, out solidExtrusion, out solidThickness)),
            0x22 => DecodeViewport(reader, year, out viewportData, out frozenViewportLayerCount),
            0x23 => WithNoText(DecodeEllipse(reader, GetStrings().BodyEndBit)),
            0x24 => WithNoText(DecodeSpline(reader, year, GetStrings().BodyEndBit, out splineData)),
            0x28 or 0x29 => WithNoText(DecodeRayOrXLine(reader, info.TypeCode == 0x28 ? DwgEntityKind.Ray : DwgEntityKind.XLine)),
            0x2C => DecodeMText(reader, GetStrings(), year, out mtextXAxis, out mtextExtrusion, out mtextLayout),
            0x2D => WithNoText(DecodeLeader(reader, GetStrings(), year, report, out leaderData)),
            0x4D => WithNoText(DecodeLwPolyline(reader, year, objectDataEndBit, report, out polylineExtrusion, out lwPolylineAppearance)),
            0x4E => DecodeHatch(reader, GetStrings(), year, report, out hatchData),
            >= 500 when info.ClassName == MultiLeaderClass => DecodeMultiLeader(reader, GetStrings(), year, out multiLeaderData),
            >= 500 when info.ClassName == ArcDimensionClass =>
                DecodeDimension(reader, GetStrings(), DimensionVariant.ArcLength, year, out dimensionData),
            _ => null,
        };

        HandleStreamReader handles;
        if (ObjectRecordPreamble.HasHandleStreamPosition(year))
        {
            // SEQEND and VERTEX_3D bodies are always read to their end, so their references cannot start earlier.
            handles = HandleStreamReader.Open(
                record, info.Handle, handleStreamBits, info.TypeCode is 0x06 or 0x0B ? reader.PositionBit : 0);
        }
        else
        {
            // Without a stored position the references can only be found right after a decoded body.
            handles = new HandleStreamReader(body is null ? null : reader, info.Handle);
        }

        var commonHandles = EntityHandles.Read(handles, new EntityHandleFlags
        {
            EntityMode = (byte)common.EntityMode,
            ReactorCount = common.ReactorCount,
            HasExtensionDictionary = !common.NoXDictionary,
            HasBookColor = common.HasBookColor,
            Linetype = (EntityPropertySource)common.LineTypeFlags,
            PlotStyle = (EntityPropertySource)common.PlotStyleFlags,
            Material = (EntityPropertySource)common.MaterialFlags,
            HasFullVisualStyle = common.HasFullVisualStyle,
            HasFaceVisualStyle = common.HasFaceVisualStyle,
            HasEdgeVisualStyle = common.HasEdgeVisualStyle,
        });
        // Until the owner can be read or is known to be absent, null is not a recoverable owner.
        ownerReadFailed = !commonHandles.IsOwnerKnown;
        ulong? layerHandle = commonHandles.Layer?.TargetOrNull;
        ulong? blockHeaderHandle = ReadTypeSpecificHandles(
            handles, commonHandles.IsComplete, info.TypeCode, year, viewportData, frozenViewportLayerCount,
            dimensionData, hatchData, leaderData, multiLeaderData, report, ownedAttributeCount, ownedVertexCount, ownedVertexCountComplete, out var ownedAttributeHandles, out ownedVertexList);
        ReportMissingBoundaryHandles(hatchData, report);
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
            PolylineExtrusion = polylineExtrusion,
            LegacyPolylineThickness = legacyPolylineThickness,
            PolylineDefaultWidths = polylineDefaultWidths,
            LegacyVertex2dWidths = legacyVertex2dWidths,
            Polyline2dFlags = polyline2dFlags,
            Polyline2dCurveType = polyline2dCurveType,
            LegacyVertex2dFlags = legacyVertex2dFlags,
            LwPolylineAppearance = lwPolylineAppearance,
            IsPolyline3dFitted = polyline3dFitted,
            LinePointExtrusion = linePointExtrusion,
            LinePointThickness = linePointThickness,
            PointRotation = pointRotation,
            CircularExtrusion = circularExtrusion,
            CircularThickness = circularThickness,
            SolidExtrusion = solidExtrusion,
            SolidThickness = solidThickness,
            TextExtrusion = textExtrusion,
            TextPlacement = textPlacement,
            Spline = splineData,
            MTextXAxis = mtextXAxis,
            MTextExtrusion = mtextExtrusion,
            MTextLayout = mtextLayout,
            FaceInvisibleEdges = faceInvisibleEdges,
            Vertex3dFlags = vertex3dFlags,
            MeshFields = meshFields,
            Text = body?.text,
            ColorIndex = common.ColorIndex,
            TrueColorRgb = common.TrueColorRgb,
            ColorBookHandle = commonHandles.BookColor?.TargetOrNull,
            LineTypeScale = common.LineTypeScale,
            LineWeight = common.LineWeight,
            IsInvisible = common.IsInvisible,
            IsModelSpace = common.EntityMode == 2,
            CommonHandles = commonHandles,
            OwnerHandle = commonHandles.Owner?.TargetOrNull,
            BlockHeaderHandle = blockHeaderHandle,
            OwnedAttributeHandles = ownedAttributeHandles,
            Viewport = viewportData,
            Attrib = attribData,
            Dimension = dimensionData,
            Hatch = hatchData,
            Leader = leaderData,
            MultiLeader = multiLeaderData,
            LayerHandle = layerHandle,
            Layer = layer,
            LayerName = layer?.Name,
            LayerColorIndex = layer?.ColorIndex,
            LayerTrueColorRgb = layer?.TrueColorRgb,
        };
    }

    private static (DwgEntityKind kind, double[]? geometry, string? text) WithNoText((DwgEntityKind kind, double[] geometry) item) =>
        (item.kind, item.geometry, null);

    /// <summary>
    /// Reads the references that follow the common ones and returns the BLOCK_RECORD of an INSERT, MINSERT or dimension.
    /// Each entity group reads its own references; what was read before a damaged one is kept.
    /// </summary>
    private static ulong? ReadTypeSpecificHandles(
        HandleStreamReader handles,
        bool commonHandlesComplete,
        ushort typeCode,
        int year,
        DwgViewportData? viewport,
        uint frozenViewportLayerCount,
        DwgDimensionData? dimension,
        DwgHatchData? hatch,
        DwgLeaderData? leader,
        DwgMultiLeaderData? multiLeader,
        Action<string>? report,
        uint ownedAttributeCount,
        uint ownedVertexCount,
        bool ownedVertexCountComplete,
        out ulong[]? ownedAttributeHandles,
        out OwnedVertexList ownedVertexList)
    {
        ownedAttributeHandles = null;
        ownedVertexList = typeCode is 0x10 or 0x1D or 0x1E && year >= 2004
            ? new(null, 0, Failed: true)
            : default;
        ulong? blockHeaderHandle = null;
        if (!commonHandlesComplete)
        {
            return null;
        }

        try
        {
            if (typeCode is 0x07 or 0x08)
            {
                ReadInsertHandles(handles, ownedAttributeCount, ref blockHeaderHandle, ref ownedAttributeHandles);
            }
            else if (typeCode is 0x0F or 0x10 or 0x1D or 0x1E && year >= 2004)
            {
                ReadPolylineHandles(handles, ownedVertexCount, ownedVertexCountComplete, ref ownedVertexList);
            }
            else if (dimension is not null)
            {
                ReadDimensionHandles(handles, dimension, ref blockHeaderHandle);
            }
            else if (leader is not null)
            {
                ReadLeaderHandles(handles, leader);
            }
            else if (multiLeader is not null)
            {
                ReadMultiLeaderHandles(handles, multiLeader, year);
            }
            else if (hatch is not null)
            {
                ReadHatchHandles(handles, hatch);
            }
            else if (viewport is not null && ObjectRecordPreamble.HasHandleStreamPosition(year))
            {
                ReadViewportHandles(handles, viewport, frozenViewportLayerCount);
            }
        }
        catch (DwgException ex)
        {
            // Return whatever was read cleanly.
            if (leader is not null || multiLeader is not null)
            {
                report?.Invoke($"The leader's references were not read completely: {ex.Message}");
            }
        }

        return blockHeaderHandle;
    }

    private static void ReadInsertHandles(HandleStreamReader handles, uint ownedAttributeCount,
        ref ulong? blockHeaderHandle, ref ulong[]? ownedAttributeHandles)
    {
        blockHeaderHandle = handles.Read(HandleReferenceKind.HardPointer).TargetOrNull;

        // ODA INSERT/MINSERT (R2004+): the BLOCK_RECORD reference is
        // followed by one handle per owned ATTRIB, then SEQEND.
        if (ownedAttributeCount > 0 && ownedAttributeCount < handles.MaxRemaining)
        {
            ulong[] attributes = ReadTargets(handles, ownedAttributeCount);
            _ = handles.Read(); // SEQEND; don't publish a truncated list.
            ownedAttributeHandles = attributes;
        }
    }

    private static void ReadViewportHandles(HandleStreamReader handles, DwgViewportData viewport, uint frozenLayerCount)
    {
        if (frozenLayerCount > handles.MaxRemaining)
        {
            return;
        }

        // ODA VIEWPORT: the frozen-layer references immediately follow the common entity handles.
        ulong[] layers = Array.FindAll(ReadTargets(handles, frozenLayerCount), h => h != 0);
        if (layers.Length > 0) viewport.FrozenLayerHandles = Array.AsReadOnly(layers);
        if (viewport.HasNonRectangularClip && handles.MaxRemaining > 0)
        {
            viewport.ClipBoundaryHandle = handles.Read().TargetOrNull;
        }
    }

    private static ulong[] ReadTargets(HandleStreamReader handles, uint count) =>
        Array.ConvertAll(handles.ReadMany(count), r => r.Target);

    /// <summary>
    /// Reads from the extended data through the lineweight, leaving the reader at the first entity-specific
    /// field. The releases that added each field are those of ODA 20.2 and 20.4.1. Releases older than R2004
    /// are not opened, so the fields that R2000 and R2004 introduced are read unconditionally.
    /// </summary>
    internal static CommonEntityData ReadCommonEntityData(BitReaderMsb reader, int year, ulong handle)
    {
        SkipExtendedData(reader);
        if (reader.ReadBit())
        {
            ulong graphicsSize = year >= 2010 ? reader.ReadPackedLong() : reader.ReadRawUInt32();
            if (graphicsSize > 64 * 1024 * 1024)
            {
                throw new DwgException($"Entity {handle:X}: graphics block of {graphicsSize} bytes exceeds the sanity cap.");
            }

            reader.SkipBytes((int)graphicsSize);
        }

        uint entityMode = reader.ReadTwoBits();
        uint reactorCount = reader.ReadPackedInt();
        bool noXdic = reader.ReadBit(); // no extension dictionary flag (R2004+)
        if (year >= 2013)
        {
            reader.ReadBit(); // has AcDs binary data
        }

        uint colorValue = reader.ReadPackedShort();
        int colorIndex = (int)(colorValue & 0x1FF);
        // ODA 2.11: ENC flags are independent of the nine-bit ACI. A book colour uses
        // a handle instead of inline RGB, even though the complex-colour bit is also set.
        bool hasBookColor = (colorValue & 0x4000) != 0;
        uint? trueColorRgb = null;
        if (!hasBookColor && (colorValue & 0x8000) != 0)
        {
            trueColorRgb = reader.ReadPackedInt() & 0x00FFFFFF;
        }

        if ((colorValue & 0x2000) != 0)
        {
            reader.ReadPackedInt(); // transparency
        }

        // ENC has no inline colour-name strings; those belong to CMC.
        double lineTypeScale = reader.ReadPackedDouble();
        uint ltypeFlags = reader.ReadTwoBits(); // linetype flags
        uint materialFlags = 0;
        if (year >= 2007)
        {
            materialFlags = reader.ReadTwoBits(); // material flags (R2007+)
            reader.ReadRawByte(); // shadow flags (R2007+)
        }

        // ODA 20.4.1 lists the plot-style flags right after the linetype flags. Observed R2010, R2013 and
        // R2018 records store them after the shadow flags; both orders take the same number of bits.
        uint plotFlags = reader.ReadTwoBits(); // plot-style flags (R2000+)

        bool hasFullVisualStyle = false;
        bool hasFaceVisualStyle = false;
        bool hasEdgeVisualStyle = false;
        if (year >= 2010)
        {
            hasFullVisualStyle = reader.ReadBit();
            hasFaceVisualStyle = reader.ReadBit();
            hasEdgeVisualStyle = reader.ReadBit();
        }

        bool isInvisible = (reader.ReadPackedShort() & 1) != 0;
        short? lineWeight = LayerParser.DecodeEntityLineWeight(reader.ReadRawByte()); // R2000+

        return new CommonEntityData(entityMode, reactorCount, noXdic, colorIndex, hasBookColor, trueColorRgb,
            lineTypeScale, ltypeFlags, plotFlags, materialFlags, hasFullVisualStyle, hasFaceVisualStyle,
            hasEdgeVisualStyle, isInvisible, lineWeight);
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

    private static (DwgEntityKind, double[], string) DecodeText(BitReaderMsb reader, RecordStringStream strings, int year,
        out DwgPoint3D? extrusion, out DwgTextPlacement? placement)
    {
        byte dataFlags = reader.ReadRawByte();
        double elevation = (dataFlags & 0x01) == 0 ? reader.ReadRawDouble() : 0.0;
        double insX = reader.ReadRawDouble();
        double insY = reader.ReadRawDouble();
        bool hasAlign = (dataFlags & 0x02) == 0;
        double alignX = hasAlign ? reader.ReadDoubleWithDefault(insX) : insX;
        double alignY = hasAlign ? reader.ReadDoubleWithDefault(insY) : insY;

        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        double thickness = ReadThickness(reader);
        double oblique = (dataFlags & 0x04) == 0 ? reader.ReadRawDouble() : 0.0;
        double rotation = (dataFlags & 0x08) == 0 ? reader.ReadRawDouble() : 0.0;
        double height = reader.ReadRawDouble();
        double widthFactor = (dataFlags & 0x10) == 0 ? reader.ReadRawDouble() : 1.0;

        string text = strings.Read(reader, "TEXT", year);

        int generation = (dataFlags & 0x20) == 0 ? (short)reader.ReadPackedShort() : 0;
        short horizAlign = (dataFlags & 0x40) == 0 ? (short)reader.ReadPackedShort() : (short)0;
        short vertAlign = (dataFlags & 0x80) == 0 ? (short)reader.ReadPackedShort() : (short)0;
        // An omitted alignment pair defaults to the insertion point.
        placement = new DwgTextPlacement(new(insX, insY, elevation),
            hasAlign || horizAlign != 0 || vertAlign != 0 ? new DwgPoint3D(alignX, alignY, elevation) : null,
            thickness, generation);

        // When alignment is specified (neither Left/Baseline nor Aligned/Fit), AutoCAD anchors at alignmentPt.
        bool useAlign = hasAlign && (horizAlign != 0 || vertAlign != 0) && horizAlign is not (3 or 5);
        double x = useAlign ? alignX : insX;
        double y = useAlign ? alignY : insY;

        return (DwgEntityKind.Text, [x, y, elevation, height, rotation, widthFactor, oblique, horizAlign, vertAlign], text);
    }

    private static (DwgEntityKind, double[], string) DecodeMText(BitReaderMsb reader, RecordStringStream strings, int year,
        out DwgPoint3D? xAxis, out DwgPoint3D? extrusion, out DwgMTextLayout? layout)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();

        double nx = reader.ReadPackedDouble();
        double ny = reader.ReadPackedDouble();
        double nz = reader.ReadPackedDouble();
        extrusion = (nx, ny, nz) == (0, 0, 1) ? null : new DwgPoint3D(nx, ny, nz);

        double xAxisX = reader.ReadPackedDouble();
        double xAxisY = reader.ReadPackedDouble();
        double xAxisZ = reader.ReadPackedDouble();
        xAxis = xAxisZ != 0 && double.IsFinite(xAxisX) && double.IsFinite(xAxisY) && double.IsFinite(xAxisZ)
            ? new DwgPoint3D(xAxisX, xAxisY, xAxisZ)
            : null;

        double rectWidth = reader.ReadPackedDouble();
        if (year >= 2007)
        {
            _ = reader.ReadPackedDouble(); // RectHeight
        }

        double textHeight = reader.ReadPackedDouble();
        uint attachment = reader.ReadPackedShort();
        uint drawingDirection = reader.ReadPackedShort();
        _ = reader.ReadPackedDouble(); // ExtentsHeight
        _ = reader.ReadPackedDouble(); // ExtentsWidth

        string text = strings.Read(reader, "MTEXT", year);

        uint lineSpacingStyle = reader.ReadPackedShort();
        double lineSpacingFactor = reader.ReadPackedDouble();
        layout = new DwgMTextLayout(drawingDirection, lineSpacingStyle, lineSpacingFactor);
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

    private static (DwgEntityKind, double[]) DecodeLine(BitReaderMsb reader,
        out DwgPoint3D? extrusion, out double thickness)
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

        thickness = ReadThickness(reader);
        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        return (DwgEntityKind.Line, [x1, y1, z1, x2, y2, z2]);
    }

    private static (DwgEntityKind, double[]) DecodeCircle(BitReaderMsb reader, out DwgPoint3D? extrusion,
        out double thickness)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double radius = reader.ReadPackedDouble();
        thickness = ReadThickness(reader);
        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        return (DwgEntityKind.Circle, [cx, cy, cz, radius]);
    }

    private static (DwgEntityKind, double[]) DecodeArc(BitReaderMsb reader, out DwgPoint3D? extrusion,
        out double thickness)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double radius = reader.ReadPackedDouble();
        thickness = ReadThickness(reader);
        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        double startAngle = reader.ReadPackedDouble();
        double endAngle = reader.ReadPackedDouble();
        return (DwgEntityKind.Arc, [cx, cy, cz, radius, startAngle, endAngle]);
    }

    private static (DwgEntityKind, double[]) DecodePoint(BitReaderMsb reader,
        out DwgPoint3D? extrusion, out double thickness, out double rotation)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();
        thickness = ReadThickness(reader);
        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        rotation = reader.ReadPackedDouble();
        return (DwgEntityKind.Point, [x, y, z]);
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

    private static (DwgEntityKind, double[]) DecodeSolidOrTrace(BitReaderMsb reader, out DwgPoint3D? extrusion, out double thickness)
    {
        thickness = ReadThickness(reader);
        double elevation = reader.ReadPackedDouble();
        double x1 = reader.ReadRawDouble();
        double y1 = reader.ReadRawDouble();
        double x2 = reader.ReadRawDouble();
        double y2 = reader.ReadRawDouble();
        double x3 = reader.ReadRawDouble();
        double y3 = reader.ReadRawDouble();
        double x4 = reader.ReadRawDouble();
        double y4 = reader.ReadRawDouble();
        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        return (DwgEntityKind.Solid, [x1, y1, elevation, x2, y2, elevation, x3, y3, elevation, x4, y4, elevation]);
    }

    private static (DwgEntityKind, double[]) DecodeFace3d(BitReaderMsb reader, out byte invisibleEdges)
    {
        bool hasNoFlags = reader.ReadBit();
        bool firstZIsZero = reader.ReadBit();
        double x1 = reader.ReadRawDouble();
        double y1 = reader.ReadRawDouble();
        double z1 = firstZIsZero ? 0.0 : reader.ReadRawDouble();
        // The zero flag omits only the first Z; later corners always store all three defaulted components.
        double x2 = reader.ReadDoubleWithDefault(x1);
        double y2 = reader.ReadDoubleWithDefault(y1);
        double z2 = reader.ReadDoubleWithDefault(z1);
        double x3 = reader.ReadDoubleWithDefault(x2);
        double y3 = reader.ReadDoubleWithDefault(y2);
        double z3 = reader.ReadDoubleWithDefault(z2);
        double x4 = reader.ReadDoubleWithDefault(x3);
        double y4 = reader.ReadDoubleWithDefault(y3);
        double z4 = reader.ReadDoubleWithDefault(z3);
        invisibleEdges = hasNoFlags ? (byte)0 : (byte)(reader.ReadPackedShort() & 0x0F);

        return (DwgEntityKind.Face3d, [x1, y1, z1, x2, y2, z2, x3, y3, z3, x4, y4, z4]);
    }

    private static (DwgEntityKind, double[]) DecodeInsert(BitReaderMsb reader, int year, bool isMInsert, out uint ownedAttributeCount)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();

        uint scaleFlag = reader.ReadTwoBits();
        double sx = 1.0, sy = 1.0, sz = 1.0;
        switch (scaleFlag)
        {
            case 0:
                sx = reader.ReadRawDouble();
                sy = reader.ReadDoubleWithDefault(sx);
                sz = reader.ReadDoubleWithDefault(sx);
                break;
            case 1:
                sx = 1.0;
                sy = reader.ReadDoubleWithDefault(1.0);
                sz = reader.ReadDoubleWithDefault(1.0);
                break;
            case 2:
                sx = reader.ReadRawDouble();
                sy = sx;
                sz = sx;
                break;
        }

        double rotation = reader.ReadPackedDouble();
        double nx = reader.ReadPackedDouble();
        double ny = reader.ReadPackedDouble();
        double nz = reader.ReadPackedDouble();

        bool hasAttribs = reader.ReadBit();
        ownedAttributeCount = hasAttribs && year >= 2004 ? reader.ReadPackedInt() : 0;

        double colCount = 1, rowCount = 1, colSpacing = 0, rowSpacing = 0;
        if (isMInsert)
        {
            colCount = reader.ReadPackedShort();
            rowCount = reader.ReadPackedShort();
            colSpacing = reader.ReadPackedDouble();
            rowSpacing = reader.ReadPackedDouble();
        }

        return (DwgEntityKind.Insert, [x, y, z, sx, sy, sz, rotation, nx, ny, nz, colCount, rowCount, colSpacing, rowSpacing]);
    }

    private static (DwgEntityKind kind, double[]? geometry, string? text) DecodeViewport(
        BitReaderMsb reader,
        int year,
        out DwgViewportData data,
        out uint frozenLayerCount)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double width = reader.ReadPackedDouble();
        double height = reader.ReadPackedDouble();
        double tx = reader.ReadPackedDouble();
        double ty = reader.ReadPackedDouble();
        double tz = reader.ReadPackedDouble();
        double dx = reader.ReadPackedDouble();
        double dy = reader.ReadPackedDouble();
        double dz = reader.ReadPackedDouble();
        double twist = reader.ReadPackedDouble();
        double viewHeight = reader.ReadPackedDouble();
        double lens = reader.ReadPackedDouble();
        _ = reader.ReadPackedDouble(); // front clip Z
        _ = reader.ReadPackedDouble(); // back clip Z
        _ = reader.ReadPackedDouble(); // snap angle

        double vcx = reader.ReadRawDouble();
        double vcy = reader.ReadRawDouble();
        for (int i = 0; i < 6; i++)
        {
            _ = reader.ReadRawDouble(); // snapBase(2), snapSpacing(2), gridSpacing(2)
        }

        _ = reader.ReadPackedShort(); // circle zoom
        if (year >= 2007)
        {
            _ = reader.ReadPackedShort(); // grid major
        }

        frozenLayerCount = reader.ReadPackedInt();
        uint statusFlags = reader.ReadPackedInt();

        data = new DwgViewportData
        {
            Center = new DwgPoint3D(cx, cy, cz),
            Width = width,
            Height = height,
            ViewTarget = new DwgPoint3D(tx, ty, tz),
            ViewDirection = new DwgPoint3D(dx, dy, dz),
            ViewCenter = new DwgPoint2D(vcx, vcy),
            ViewHeight = viewHeight,
            TwistAngleRadians = twist,
            LensLength = lens,
            StatusFlags = statusFlags,
        };

        return (DwgEntityKind.Viewport, null, null);
    }

    internal static DwgPoint2D ReadRawPoint2d(BitReaderMsb reader) =>
        new(reader.ReadRawDouble(), reader.ReadRawDouble());

    internal static DwgPoint2D ReadPackedPoint2d(BitReaderMsb reader) =>
        new(reader.ReadPackedDouble(), reader.ReadPackedDouble());

    private static DwgPoint3D ReadPackedPoint3d(BitReaderMsb reader) =>
        new(reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble());

    private static (DwgEntityKind, double[], string) DecodeAttribOrAttDef(
        BitReaderMsb reader,
        RecordStringStream strings,
        int year,
        bool isAttDef,
        out DwgAttribData attrib,
        out DwgPoint3D? extrusion)
    {
        (_, double[] geometry, string text) = DecodeText(reader, strings, year, out extrusion, out _);
        if (year >= 2010)
        {
            _ = reader.ReadRawByte(); // version / is_locked_in_block
        }

        if (year >= 2018)
        {
            byte mtextType = reader.ReadRawByte();
            if (mtextType > 1 && reader.RemainingBits > 64)
            {
                (_, _, string embedded) = DecodeMText(reader, strings, year, out _, out _, out _);
                if (string.IsNullOrEmpty(text))
                {
                    text = embedded;
                }
            }
        }

        string tag = strings.Read(reader, isAttDef ? "ATTDEF.tag" : "ATTRIB.tag", year);
        _ = reader.ReadPackedShort(); // field_length
        byte flags = reader.ReadRawByte();
        if (year >= 2007)
        {
            _ = reader.ReadBit(); // lock_position_flag
        }

        string? prompt = isAttDef ? strings.Read(reader, "ATTDEF.prompt", year) : null;
        attrib = new DwgAttribData
        {
            Tag = tag,
            Prompt = prompt,
            Flags = flags,
        };
        return (isAttDef ? DwgEntityKind.AttDef : DwgEntityKind.Attrib, geometry, text);
    }
}
