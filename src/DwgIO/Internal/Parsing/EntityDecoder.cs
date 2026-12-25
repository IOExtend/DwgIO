using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Decodes entity records: the common entity preamble followed by the
/// type-specific body for LINE, CIRCLE, ARC, POINT, LWPOLYLINE, ELLIPSE, SOLID, TRACE, 3DFACE, RAY, XLINE,
/// INSERT, MINSERT and BLOCK; other entity codes are reported by name only.
/// </summary>
internal static class EntityDecoder
{
    private const int MaxPolylineVertices = 1_000_000;

    /// <summary>Owned vertex references of a 3D polyline, in stored order, with its trailing SEQEND reference.</summary>
    internal readonly record struct OwnedVertexList(ulong[]? Handles, ulong Terminator, bool Failed);

    /// <summary>One stored VERTEX_3D: owner reference, world point and DXF 70 role flags.</summary>
    internal readonly record struct Vertex3d(ulong? Owner, DwgPoint3D Point, byte RoleFlags)
    {
        private const byte FitRoleMask = 1 | 2 | 8 | 16;

        /// <summary>Whether the stored role marks a curve-fit or spline-fit vertex, tangent or frame control point.</summary>
        public bool IsFittedRole => (RoleFlags & FitRoleMask) != 0;
    }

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

    internal static DwgEntity? Decode(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        out OwnedVertexList ownedVertexList,
        out bool ownerReadFailed,
        bool forceEntity = false,
        IReadOnlyDictionary<ulong, DwgLayerInfo>? layersByHandle = null,
        ushort codepage = 30)
    {
        ownedVertexList = default;
        ownerReadFailed = false;
        if (!forceEntity && !IsEntityCode(info.TypeCode))
        {
            return null;
        }

        var reader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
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
        DwgInsertData? insertData = null;
        string? blockName = null;
        uint ownedAttributeCount = 0;
        uint ownedVertexCount = 0;
        bool ownedVertexCountComplete = true;
        DwgDimensionData? dimensionData = null;
        DwgHatchData? hatchData = null;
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
        DwgSplineDefinition? splineDefinition = null;
        DwgPoint3D? mtextXAxis = null;
        DwgPoint3D? mtextExtrusion = null;
        DwgMTextLayout? mtextLayout = null;
        byte faceInvisibleEdges = 0;
        bool polyline3dFitted = false;
        byte vertex3dFlags = 0;
        (DwgEntityKind kind, double[]? geometry, string? text)? body = info.TypeCode switch
        {
            0x01 => DecodeText(reader, GetStrings(), year, out textExtrusion, out textPlacement),
            0x02 => DecodeAttribOrAttDef(reader, GetStrings(), year, isAttDef: false, out attribData, out textExtrusion, out textPlacement),
            0x03 => DecodeAttribOrAttDef(reader, GetStrings(), year, isAttDef: true, out attribData, out textExtrusion, out textPlacement),
            0x04 => DecodeBlock(reader, GetStrings(), year, out blockName),
            0x05 => (DwgEntityKind.EndBlk, null, null),
            0x06 => (DwgEntityKind.SeqEnd, null, null),
            0x07 => WithNoText(DecodeInsert(reader, year, isMInsert: false, out insertData, out ownedAttributeCount)),
            0x08 => WithNoText(DecodeInsert(reader, year, isMInsert: true, out insertData, out ownedAttributeCount)),
            0x0A => WithNoText(DecodeVertex2d(reader, year, objectDataEndBit, out legacyVertex2dWidths, out legacyVertex2dFlags)),
            0x0B => WithNoText(DecodeVertex3d(reader, objectDataEndBit, handleStreamUnreadable, out vertex3dFlags)),
            0x0F => WithNoText(DecodePolyline2d(reader, year, objectDataEndBit, out polylineExtrusion, out legacyPolylineThickness, out polylineDefaultWidths,
                out polyline2dFlags, out polyline2dCurveType, out ownedVertexCount, out ownedVertexCountComplete)),
            0x10 => WithNoText(DecodePolyline3d(reader, year, objectDataEndBit, out ownedVertexCount, out polyline3dFitted)),
            0x11 => WithNoText(DecodeArc(reader, out circularExtrusion, out circularThickness)),
            0x12 => WithNoText(DecodeCircle(reader, out circularExtrusion, out circularThickness)),
            0x13 => WithNoText(DecodeLine(reader, out linePointExtrusion, out linePointThickness)),
            >= 0x14 and <= 0x1A => DecodeDimension(reader, GetStrings(), info.TypeCode, year, out dimensionData),
            0x1B => WithNoText(DecodePoint(reader, out linePointExtrusion, out linePointThickness, out pointRotation)),
            0x1C => WithNoText(DecodeFace3d(reader, out faceInvisibleEdges)),
            0x1F or 0x20 => WithNoText(DecodeSolidOrTrace(reader, out solidExtrusion, out solidThickness)),
            0x22 => DecodeViewport(reader, year, out viewportData, out frozenViewportLayerCount),
            0x23 => WithNoText(DecodeEllipse(reader)),
            0x24 => WithNoText(DecodeSpline(reader, year, out splineDefinition)),
            0x28 or 0x29 => WithNoText(DecodeRayOrXLine(reader, info.TypeCode == 0x28 ? DwgEntityKind.Ray : DwgEntityKind.XLine)),
            0x2C => DecodeMText(reader, GetStrings(), year, out mtextXAxis, out mtextExtrusion, out mtextLayout),
            0x2D => WithNoText(DecodeLeader(reader)),
            0x4D => WithNoText(DecodeLwPolyline(reader, year, objectDataEndBit, out polylineExtrusion, out lwPolylineAppearance)),
            0x4E => DecodeHatch(reader, GetStrings(), year, out hatchData),
            _ => null,
        };

        (ulong? ownerHandle, ulong? layerHandle, ulong? blockHeaderHandle, ulong? bookColorHandle) = TryReadEntityHandles(
            reader,
            info,
            year,
            handleStreamBits,
            common.EntityMode,
            common.ReactorCount,
            common.NoXDictionary,
            common.HasBookColor,
            common.LineTypeFlags,
            common.PlotStyleFlags,
            common.MaterialFlags,
            common.HasFullVisualStyle,
            common.HasFaceVisualStyle,
            common.HasEdgeVisualStyle,
            bodyDecoded: body is not null, viewportData, frozenViewportLayerCount,
            hasAttributes: insertData?.HasAttributes ?? false, ownedAttributeCount,
            ownedVertexCount, ownedVertexCountComplete, out var ownedAttributeHandles, out var seqEndHandle,
            out ownedVertexList, out ownerReadFailed);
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
            SplineDefinition = splineDefinition,
            MTextXAxis = mtextXAxis,
            MTextExtrusion = mtextExtrusion,
            MTextLayout = mtextLayout,
            FaceInvisibleEdges = faceInvisibleEdges,
            Vertex3dFlags = vertex3dFlags,
            Text = body?.text,
            ColorIndex = common.ColorIndex,
            TrueColorRgb = common.TrueColorRgb,
            ColorBookHandle = bookColorHandle,
            LineTypeScale = common.LineTypeScale,
            LineWeight = common.LineWeight,
            IsInvisible = common.IsInvisible,
            IsModelSpace = common.EntityMode == 2,
            OwnerHandle = ownerHandle,
            BlockHeaderHandle = blockHeaderHandle,
            OwnedAttributeHandles = ownedAttributeHandles,
            SeqEndHandle = seqEndHandle,
            Insert = insertData,
            BlockName = blockName,
            Viewport = viewportData,
            Attrib = attribData,
            Dimension = dimensionData,
            Hatch = hatchData,
            LayerHandle = layerHandle,
            LayerName = layer?.Name,
            LayerColorIndex = layer?.ColorIndex,
            LayerTrueColorRgb = layer?.TrueColorRgb,
        };
    }

    private static (DwgEntityKind kind, double[]? geometry, string? text) WithNoText((DwgEntityKind kind, double[] geometry) item) =>
        (item.kind, item.geometry, null);

    private static (ulong? OwnerHandle, ulong? LayerHandle, ulong? BlockHeaderHandle, ulong? ColorBookHandle) TryReadEntityHandles(
        BitReaderMsb reader,
        DwgObjectInfo info,
        int year,
        ulong handleStreamBits,
        uint entityMode,
        uint reactorCount,
        bool noXdic,
        bool hasBookColor,
        uint ltypeFlags,
        uint plotFlags,
        uint materialFlags,
        bool hasFullVisualStyle,
        bool hasFaceVisualStyle,
        bool hasEdgeVisualStyle,
        bool bodyDecoded,
        DwgViewportData? viewport,
        uint frozenViewportLayerCount,
        bool hasAttributes,
        uint ownedAttributeCount,
        uint ownedVertexCount,
        bool ownedVertexCountComplete,
        out ulong[]? ownedAttributeHandles,
        out ulong? seqEndHandle,
        out OwnedVertexList ownedVertexList,
        out bool ownerReadFailed)
    {
        ownedAttributeHandles = null;
        seqEndHandle = null;
        ownedVertexList = info.TypeCode == 0x10 && year >= 2004
            ? new(null, 0, Failed: true)
            : default;
        // Until the owner can be read or is known to be absent, null is not a recoverable owner.
        ownerReadFailed = true;
        if (ObjectRecordPreamble.HasHandleStreamPosition(year))
        {
            if (handleStreamBits == 0 || handleStreamBits > (ulong)info.BitsLength * 8)
            {
                return (null, null, null, null);
            }

            int handleStartBit = info.BitsLength * 8 - (int)handleStreamBits;
            if (handleStartBit < 0 || handleStartBit >= info.BitsLength * 8
                || (info.TypeCode is 0x06 or 0x0B && handleStartBit < reader.PositionBit))
            {
                return (null, null, null, null);
            }

            reader.SeekBit(handleStartBit);
        }
        else if (!bodyDecoded)
        {
            return (null, null, null, null);
        }

        ulong? ownerHandle = null;
        ulong? layerHandle = null;
        ulong? blockHeaderHandle = null;
        ulong? bookColorHandle = null;
        try
        {
            if (entityMode == 0)
            {
                if (reader.RemainingBits < 8)
                {
                    return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
                }

                ulong resolvedOwner = reader.ReadHandle().ResolveTarget(info.Handle);
                ownerHandle = resolvedOwner == 0 ? null : resolvedOwner;
            }
            ownerReadFailed = false;

            for (uint i = 0; i < reactorCount && i < 65535; i++)
            {
                if (reader.RemainingBits < 8)
                {
                    return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
                }

                _ = reader.ReadHandle();
            }

            if (!noXdic)
            {
                if (reader.RemainingBits < 8)
                {
                    return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
                }

                _ = reader.ReadHandle(); // XdicObj
            }

            // ODA 20.4.2: the optional colour-book pointer precedes LAYER.
            if (year >= 2004 && hasBookColor)
            {
                if (reader.RemainingBits < 8)
                {
                    return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
                }

                ulong resolvedBookColor = reader.ReadHandle().ResolveTarget(info.Handle);
                bookColorHandle = resolvedBookColor == 0 ? null : resolvedBookColor;
            }

            if (reader.RemainingBits < 8)
            {
                return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
            }

            ulong resolvedLayer = reader.ReadHandle().ResolveTarget(info.Handle);
            layerHandle = resolvedLayer == 0 ? null : resolvedLayer;

            // Optional common entity handles preceding entity-specific handles (BLOCK_RECORD for INSERT/MINSERT).
            if (ltypeFlags == 3 && reader.RemainingBits >= 8)
            {
                _ = reader.ReadHandle();
            }

            // ODA 20.4.2: the material handle precedes the plot-style handle.
            if (year >= 2007 && materialFlags == 3 && reader.RemainingBits >= 8)
            {
                _ = reader.ReadHandle();
            }

            if (year >= 2000 && plotFlags == 3 && reader.RemainingBits >= 8)
            {
                _ = reader.ReadHandle();
            }

            if (year >= 2010)
            {
                if (hasFullVisualStyle && reader.RemainingBits >= 8)
                {
                    _ = reader.ReadHandle();
                }

                if (hasFaceVisualStyle && reader.RemainingBits >= 8)
                {
                    _ = reader.ReadHandle();
                }

                if (hasEdgeVisualStyle && reader.RemainingBits >= 8)
                {
                    _ = reader.ReadHandle();
                }
            }

            if (info.TypeCode is 0x07 or 0x08 && reader.RemainingBits >= 8)
            {
                ulong resolvedBlock = reader.ReadHandle().ResolveTarget(info.Handle);
                blockHeaderHandle = resolvedBlock == 0 ? null : resolvedBlock;

                // ODA INSERT/MINSERT (R2004+): the BLOCK_RECORD reference is
                // followed by one handle per owned ATTRIB, then SEQEND.
                if (hasAttributes && year >= 2004 && ownedAttributeCount < reader.RemainingBits / 8)
                {
                    var handles = new ulong[ownedAttributeCount];
                    for (int i = 0; i < handles.Length; i++)
                    {
                        handles[i] = reader.ReadHandle().ResolveTarget(info.Handle);
                    }

                    ulong seqEnd = reader.ReadHandle().ResolveTarget(info.Handle);
                    seqEndHandle = seqEnd == 0 ? null : seqEnd;
                    ownedAttributeHandles = handles; // only after SEQEND: don't publish a truncated list.
                }
            }
            else if (info.TypeCode is 0x0F or 0x10 && year >= 2004)
            {
                // DWG R2004+: vertex ownership references are in drawing order, then SEQEND.
                // Read and validate them even below the two-vertex rendering minimum.
                if (ownedVertexCountComplete && ownedVertexCount <= MaxPolylineVertices && ownedVertexCount < reader.RemainingBits / 8)
                {
                    var handles = new ulong[ownedVertexCount];
                    for (int i = 0; i < handles.Length; i++)
                    {
                        handles[i] = reader.ReadHandle().ResolveTarget(info.Handle);
                    }

                    ulong terminator = reader.ReadHandle().ResolveTarget(info.Handle);
                    if (terminator != 0)
                    {
                        ownedVertexList = new(handles, terminator, Failed: false);
                    }
                }
            }
            else if (info.TypeCode is >= 0x14 and <= 0x1A && reader.RemainingBits >= 8)
            {
                _ = reader.ReadHandle(); // dimstyle handle
                if (reader.RemainingBits >= 8)
                {
                    ulong resolvedBlock = reader.ReadHandle().ResolveTarget(info.Handle);
                    blockHeaderHandle = resolvedBlock == 0 ? null : resolvedBlock;
                }
            }

            if (viewport is not null && ObjectRecordPreamble.HasHandleStreamPosition(year)
                && frozenViewportLayerCount <= reader.RemainingBits / 8)
            {
                // ODA VIEWPORT: the frozen-layer references immediately follow the common entity handles.
                var layers = new List<ulong>((int)Math.Min(frozenViewportLayerCount, 64));
                for (uint i = 0; i < frozenViewportLayerCount; i++)
                {
                    ulong handle = reader.ReadHandle().ResolveTarget(info.Handle);
                    if (handle != 0) layers.Add(handle);
                }
                if (layers.Count > 0) viewport.FrozenLayerHandles = layers.AsReadOnly();
                if (viewport.HasNonRectangularClip && reader.RemainingBits >= 8)
                {
                    ulong handle = reader.ReadHandle().ResolveTarget(info.Handle);
                    if (handle != 0) viewport.ClipBoundaryHandle = handle;
                }
            }

            return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
        }
        catch (DwgException)
        {
            return (ownerHandle, layerHandle, blockHeaderHandle, bookColorHandle);
        }
    }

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
            // Bit 1 is a background fill; bit 16 is a text frame (R2018+), which stores the same fields.
            uint bgFlags = reader.ReadPackedInt();
            if ((bgFlags & 0x01) != 0 || (year >= 2018 && (bgFlags & 0x10) != 0))
            {
                _ = reader.ReadPackedDouble(); // BackgroundScaleFactor
                _ = reader.ReadPackedShort(); // fill colour index
                _ = reader.ReadPackedInt(); // fill colour RGB
                byte colorNames = reader.ReadRawByte();
                if ((colorNames & 0x01) != 0)
                {
                    _ = strings.Read(reader, "MTEXT.fillColorName", year);
                }

                if ((colorNames & 0x02) != 0)
                {
                    _ = strings.Read(reader, "MTEXT.fillColorBook", year);
                }

                _ = reader.ReadPackedInt(); // fill transparency, also stored for the drawing window colour
            }
        }

        double rotation = Math.Atan2(xAxisY, xAxisX);
        return (DwgEntityKind.MText, [x, y, z, textHeight, rotation, rectWidth, attachment], text);
    }

    /// <summary>
    /// Reads the MTEXT stored inside a multiline R2018+ ATTRIB or ATTDEF and returns its text.
    /// </summary>
    /// <remarks>
    /// The embedded object has no size, type or handle of its own. It starts at the entity mode of the common
    /// entity data, continues with the MTEXT body, and ends with the annotation fields that R2018 appends to MTEXT.
    /// Its handles follow those of the attribute in the handle stream.
    /// </remarks>
    private static string ReadEmbeddedMText(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        _ = reader.ReadTwoBits(); // entity mode
        _ = reader.ReadPackedInt(); // reactor count
        _ = reader.ReadBit(); // no extension dictionary
        _ = reader.ReadBit(); // has AcDs binary data
        uint color = reader.ReadPackedShort();
        if ((color & 0xC000) == 0x8000)
        {
            _ = reader.ReadPackedInt(); // RGB; a book colour is a handle instead
        }

        if ((color & 0x2000) != 0)
        {
            _ = reader.ReadPackedInt(); // transparency
        }

        _ = reader.ReadPackedDouble(); // linetype scale
        _ = reader.ReadBits(2 + 2 + 8 + 2); // linetype, material, shadow and plot style flags
        _ = reader.ReadBits(3); // visual style flags
        _ = reader.ReadPackedShort(); // invisibility
        _ = reader.ReadRawByte(); // lineweight

        (_, _, string text) = DecodeMText(reader, strings, year, out _, out _, out _);

        bool isNotAnnotative = reader.ReadBit();
        if (!isNotAnnotative)
        {
            return text;
        }

        _ = reader.ReadPackedShort(); // class version
        _ = reader.ReadBit(); // default flag
        _ = reader.ReadPackedInt(); // attachment
        _ = ReadPackedPoint3d(reader); // X axis direction
        _ = ReadPackedPoint3d(reader); // insertion point
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadPackedDouble(); // rectangle width and height, extents width and height
        }

        uint columnType = reader.ReadPackedShort();
        if (columnType != 0)
        {
            uint columnCount = reader.ReadPackedInt();
            _ = reader.ReadPackedDouble(); // column width
            _ = reader.ReadPackedDouble(); // gutter
            bool autoHeight = reader.ReadBit();
            _ = reader.ReadBit(); // flow reversed
            if (!autoHeight && columnType == 2)
            {
                // Each height takes at least two bits, so a damaged count ends at the record's last bit.
                for (uint i = 0; i < columnCount; i++)
                {
                    _ = reader.ReadPackedDouble();
                }
            }
        }

        return text;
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

    private static (DwgEntityKind, double[]) DecodeLwPolyline(BitReaderMsb reader, int year, int dataEndBit,
        out DwgPoint3D? extrusion, out DwgLwPolylineAppearance? appearance)
    {
        uint flags = reader.ReadPackedShort();
        double constantWidth = (flags & 0x04) != 0 ? reader.ReadPackedDouble() : 0;
        double elevation = (flags & 0x08) != 0 ? reader.ReadPackedDouble() : 0.0;
        double thickness = (flags & 0x02) != 0 ? reader.ReadPackedDouble() : 0;

        extrusion = (flags & 0x01) != 0 ? ReadPackedPoint3d(reader) : null;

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

        // Vertex identifiers follow the bulges, then come start/end width pairs. The DXF
        // writer needs the full width array to keep each pair attached to its own vertex.
        DwgPoint2D[]? widths = null;
        if (widthCount != 0 && widthCount == pointCount)
        {
            widths = TryReadLwPolylineWidths(reader, (int)vertexIdCount, (int)pointCount, dataEndBit);
        }

        // Do not substitute a constant width for a width array that was not decoded.
        if (widthCount != 0 && widths is null)
            constantWidth = 0;
        bool linetypeGeneration = (flags & 0x100) != 0;
        appearance = constantWidth != 0 || thickness != 0 || widths is not null || linetypeGeneration
            ? new(constantWidth, thickness, widths, linetypeGeneration) : null;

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

    private static DwgPoint2D[]? TryReadLwPolylineWidths(BitReaderMsb reader, int vertexIdCount, int pointCount,
        int dataEndBit)
    {
        try
        {
            if (reader.PositionBit > dataEndBit)
            {
                return null;
            }

            for (int i = 0; i < vertexIdCount; i++)
            {
                _ = reader.ReadPackedInt();
                if (reader.PositionBit > dataEndBit)
                {
                    return null;
                }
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

            return widths;
        }
        catch (DwgException)
        {
            // A truncated vertex-ID or width array must not discard the already decoded centerline.
            return null;
        }
    }

    private static (DwgEntityKind kind, double[]? geometry, string? text) DecodeBlock(BitReaderMsb reader,
        RecordStringStream strings, int year, out string blockName)
    {
        blockName = strings.Read(reader, "BLOCK", year);
        return (DwgEntityKind.Block, null, null);
    }

    private static (DwgEntityKind, double[]) DecodeInsert(BitReaderMsb reader, int year, bool isMInsert,
        out DwgInsertData data, out uint ownedAttributeCount)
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

        int colCount = 1, rowCount = 1;
        double colSpacing = 0, rowSpacing = 0;
        if (isMInsert)
        {
            colCount = (int)reader.ReadPackedShort();
            rowCount = (int)reader.ReadPackedShort();
            colSpacing = reader.ReadPackedDouble();
            rowSpacing = reader.ReadPackedDouble();
        }

        data = new DwgInsertData
        {
            InsertionPoint = new DwgPoint3D(x, y, z),
            Scale = new DwgPoint3D(sx, sy, sz),
            Rotation = rotation,
            Extrusion = new DwgPoint3D(nx, ny, nz),
            HasAttributes = hasAttribs,
            ColumnCount = colCount,
            RowCount = rowCount,
            ColumnSpacing = colSpacing,
            RowSpacing = rowSpacing,
        };

        return (DwgEntityKind.Insert, [x, y, z, sx, sy, sz, rotation, nx, ny, nz, colCount, rowCount, colSpacing, rowSpacing]);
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
        thickness = ReadThickness(reader);
        double elevation = reader.ReadPackedDouble();
        var normal = ReadExtrusion(reader);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        ownedVertexCount = 0;
        ownedVertexCountComplete = true;
        if (year >= 2004)
        {
            ownedVertexCount = reader.ReadPackedInt();
            if (reader.PositionBit > dataEndBit)
            {
                // An incomplete count can borrow bits from the handle stream; keep record order as the fallback.
                ownedVertexCount = 0;
                ownedVertexCountComplete = false;
            }
        }

        return (DwgEntityKind.Polyline, [(flags & 1) != 0 ? 1.0 : 0.0, elevation]);
    }

    private static (DwgEntityKind, double[]) DecodeVertex2d(BitReaderMsb reader, int year, int dataEndBit,
        out DwgPoint2D? widths, out byte? flags)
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
        if (year >= 2010)
        {
            _ = reader.ReadPackedInt(); // vertex id
            EnsureWithinBody();
        }

        _ = reader.ReadPackedDouble(); // tangent dir
        EnsureWithinBody();
        return (DwgEntityKind.Unknown, [x, y, z, bulge]);
    }

    private static (DwgEntityKind, double[]) DecodePolyline3d(BitReaderMsb reader, int year, int dataEndBit,
        out uint ownedVertexCount, out bool fitted)
    {
        byte splineFlags = reader.ReadRawByte();
        byte flags = reader.ReadRawByte();
        // The stored curve type bits mark curve-fit (5) and spline-fit (6) paths.
        fitted = (splineFlags & 0x03) != 0;
        ownedVertexCount = year >= 2004 ? reader.ReadPackedInt() : 0;
        if (year >= 2004 && reader.PositionBit > dataEndBit)
        {
            throw new DwgException("POLYLINE_3D owned vertex count crosses the handle stream boundary.");
        }

        return (DwgEntityKind.Polyline3d, [(flags & 1) != 0 ? 1.0 : 0.0]);
    }

    private static (DwgEntityKind, double[]) DecodeVertex3d(BitReaderMsb reader, int dataEndBit,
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

        return (DwgEntityKind.Unknown, [x, y, z, 0.0]);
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

    private static (DwgEntityKind, double[]) DecodeSpline(BitReaderMsb reader, int year, out DwgSplineDefinition? definition)
    {
        definition = null;
        uint scenario = reader.ReadPackedInt();
        if (year >= 2013)
        {
            _ = reader.ReadPackedInt(); // spline flags 1
            _ = reader.ReadPackedInt(); // knot parameterization
        }

        bool closed = false;
        var pts = new List<(double X, double Y, double Z)>();

        if (scenario == 1)
        {
            int degree = (int)reader.ReadPackedInt();
            bool rational = reader.ReadBit();
            closed = reader.ReadBit();
            bool periodic = reader.ReadBit();
            double knotTolerance = reader.ReadPackedDouble();
            double controlTolerance = reader.ReadPackedDouble();
            uint numKnots = reader.ReadPackedInt();
            uint numCtrl = reader.ReadPackedInt();
            bool weighted = reader.ReadBit();

            if (numKnots > MaxPolylineVertices || numCtrl > MaxPolylineVertices)
            {
                throw new DwgException($"SPLINE element count ({numCtrl}) exceeds safety cap.");
            }

            var knots = new double[numKnots];
            for (int i = 0; i < (int)numKnots; i++)
            {
                knots[i] = reader.ReadPackedDouble();
            }

            var ctrls = new (double X, double Y, double Z, double W)[numCtrl];
            for (int i = 0; i < (int)numCtrl; i++)
            {
                double x = reader.ReadPackedDouble();
                double y = reader.ReadPackedDouble();
                double z = reader.ReadPackedDouble();
                double w = weighted ? reader.ReadPackedDouble() : 1.0;
                ctrls[i] = (x, y, z, w);
            }

            definition = new DwgSplineDefinition(degree, rational, closed, periodic, knotTolerance, controlTolerance, knots, ctrls);
            pts = SplineEvaluator.Evaluate(degree, knots, ctrls, closed);
        }
        else if (scenario == 2)
        {
            _ = reader.ReadPackedDouble(); // fit tolerance
            for (int i = 0; i < 6; i++)
            {
                _ = reader.ReadPackedDouble(); // start + end tangents
            }

            uint numFit = reader.ReadPackedInt();
            if (numFit > MaxPolylineVertices)
            {
                throw new DwgException($"SPLINE fit point count ({numFit}) exceeds safety cap.");
            }

            for (int i = 0; i < (int)numFit; i++)
            {
                pts.Add((reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble()));
            }
        }

        var payload = new double[1 + pts.Count * 3];
        payload[0] = closed ? 1.0 : 0.0;
        for (int i = 0; i < pts.Count; i++)
        {
            int o = 1 + i * 3;
            payload[o] = pts[i].X;
            payload[o + 1] = pts[i].Y;
            payload[o + 2] = pts[i].Z;
        }

        return (DwgEntityKind.Spline, payload);
    }

    private static DwgPoint3D ReadPackedPoint3d(BitReaderMsb reader) =>
        new(reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble());

    private static (DwgEntityKind, double[], string) DecodeAttribOrAttDef(
        BitReaderMsb reader,
        RecordStringStream strings,
        int year,
        bool isAttDef,
        out DwgAttribData attrib,
        out DwgPoint3D? extrusion,
        out DwgTextPlacement? placement)
    {
        (_, double[] geometry, string text) = DecodeText(reader, strings, year, out extrusion, out placement);
        if (year >= 2010)
        {
            _ = reader.ReadRawByte(); // version / is_locked_in_block
        }

        bool hasMTextValue = false;
        if (year >= 2018)
        {
            // 1 = single line, 2 = multiline ATTRIB, 4 = multiline ATTDEF.
            byte attributeType = reader.ReadRawByte();
            if (attributeType > 1)
            {
                // The single-line string is a plain copy that can be out of date, so the MTEXT value wins.
                string embedded = ReadEmbeddedMText(reader, strings, year);
                if (embedded.Length > 0)
                {
                    text = embedded;
                    hasMTextValue = true;
                }

                uint annotationBytes = reader.ReadPackedShort();
                if (annotationBytes > 0)
                {
                    reader.SkipBytes((int)annotationBytes);
                    _ = reader.ReadPackedShort(); // the registered application is in the handle stream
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
            HasMTextValue = hasMTextValue,
        };
        return (isAttDef ? DwgEntityKind.AttDef : DwgEntityKind.Attrib, geometry, text);
    }

    private static (DwgEntityKind, double[]?, string?) DecodeDimension(
        BitReaderMsb reader,
        RecordStringStream strings,
        ushort typeCode,
        int year,
        out DwgDimensionData data)
    {
        if (year >= 2010)
        {
            _ = reader.ReadRawByte(); // class_version
        }

        var extrusion = ReadPackedPoint3d(reader);
        double textMidX = reader.ReadRawDouble();
        double textMidY = reader.ReadRawDouble();
        double elevation = reader.ReadPackedDouble();
        byte flags = reader.ReadRawByte();
        string userText = strings.Read(reader, "DIMENSION.userText", year);
        _ = reader.ReadPackedDouble(); // text_rotation
        _ = reader.ReadPackedDouble(); // horiz_dir
        _ = ReadPackedPoint3d(reader); // ins_scale
        _ = reader.ReadPackedDouble(); // ins_rotation

        double measurement = 0;
        if (year >= 2000)
        {
            _ = reader.ReadPackedShort(); // attachment
            _ = reader.ReadPackedShort(); // lspace_style
            _ = reader.ReadPackedDouble(); // lspace_factor
            measurement = reader.ReadPackedDouble(); // actual_measurement
        }

        if (year >= 2007)
        {
            _ = reader.ReadBit(); // unknown
            _ = reader.ReadBit(); // flip_arrow1
            _ = reader.ReadBit(); // flip_arrow2
        }

        _ = reader.ReadRawDouble();
        _ = reader.ReadRawDouble(); // clone_ins_pt

        var defPt = default(DwgPoint3D);
        DwgPoint3D? xline1 = null;
        DwgPoint3D? xline2 = null;
        switch (typeCode)
        {
            case 0x14: // DIMENSION_ORDINATE
                defPt = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                _ = reader.ReadRawByte();
                break;
            case 0x15: // DIMENSION_LINEAR
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                defPt = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // oblique_angle
                _ = reader.ReadPackedDouble(); // dim_rotation
                break;
            case 0x16: // DIMENSION_ALIGNED
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                defPt = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // oblique_angle
                break;
            case 0x17: // DIMENSION_ANG3PT
                defPt = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                _ = ReadPackedPoint3d(reader); // center_pt
                break;
            case 0x18: // DIMENSION_ANG2LN
                _ = reader.ReadRawDouble();
                _ = reader.ReadRawDouble(); // xline2end
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                _ = ReadPackedPoint3d(reader); // xline2start
                defPt = ReadPackedPoint3d(reader);
                break;
            case 0x19: // DIMENSION_RADIUS
                defPt = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // leader_len
                break;
            case 0x1A: // DIMENSION_DIAMETER
                xline1 = ReadPackedPoint3d(reader);
                defPt = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // leader_len
                break;
        }

        data = new DwgDimensionData
        {
            UserText = userText,
            ActualMeasurement = measurement,
            TextMidPoint = new DwgPoint2D(textMidX, textMidY),
            Elevation = elevation,
            Extrusion = extrusion,
            DefinitionPoint = defPt,
            XLine1Point = xline1,
            XLine2Point = xline2,
            Flags = flags,
        };
        return (DwgEntityKind.Dimension, null, string.IsNullOrEmpty(userText) ? null : userText);
    }

    private static (DwgEntityKind, double[]) DecodeLeader(BitReaderMsb reader)
    {
        _ = reader.ReadBit(); // unknown_bit_1
        _ = reader.ReadPackedShort(); // annot_type
        uint pathType = reader.ReadPackedShort();
        uint numPoints = reader.ReadPackedInt();
        if (numPoints > MaxPolylineVertices)
        {
            throw new DwgException($"LEADER vertex count ({numPoints}) exceeds safety cap.");
        }

        var payload = new double[1 + (int)numPoints * 3];
        payload[0] = pathType;
        for (int i = 0; i < (int)numPoints; i++)
        {
            int o = 1 + i * 3;
            payload[o] = reader.ReadPackedDouble();
            payload[o + 1] = reader.ReadPackedDouble();
            payload[o + 2] = reader.ReadPackedDouble();
        }

        return (DwgEntityKind.Leader, payload);
    }

    private static (DwgEntityKind, double[]?, string?) DecodeHatch(
        BitReaderMsb reader,
        RecordStringStream strings,
        int year,
        out DwgHatchData hatch)
    {
        bool isGradient = false;
        DwgHatchGradient? gradient = null;
        if (year >= 2004)
        {
            isGradient = reader.ReadPackedInt() != 0;
            _ = reader.ReadPackedInt(); // reserved
            double gradientAngle = reader.ReadPackedDouble();
            double gradientShift = reader.ReadPackedDouble();
            bool singleColor = reader.ReadPackedInt() != 0;
            double tint = reader.ReadPackedDouble();
            uint numColors = reader.ReadPackedInt();
            if (isGradient && numColors > 1000)
            {
                throw new DwgException($"HATCH gradient color count ({numColors}) exceeds safety cap.");
            }

            List<DwgHatchGradientStop>? stops = isGradient ? [] : null;
            for (uint c = 0; c < numColors && c <= 1000; c++)
            {
                double position = reader.ReadPackedDouble();
                // ODA 20.4.75: the gradient stop uses a CMC-style colour,
                // not the common entity ENC flags. RGB and the colour byte
                // are present even when the index is zero.
                ushort index = (ushort)reader.ReadPackedShort();
                uint rgb = reader.ReadPackedInt();
                byte colorByte = reader.ReadRawByte();
                stops?.Add(new(position, index, rgb, colorByte));
            }

            string gradientName = strings.Read(reader, "HATCH.gradientName", year);
            if (isGradient)
            {
                gradient = new DwgHatchGradient
                {
                    Name = gradientName,
                    AngleRadians = gradientAngle,
                    Shift = gradientShift,
                    IsSingleColor = singleColor,
                    Tint = tint,
                    Stops = stops!,
                };
            }
        }

        double elevation = reader.ReadPackedDouble();
        var extrusion = ReadPackedPoint3d(reader);
        string patternName = strings.Read(reader, "HATCH.name", year);
        bool isSolidFill = reader.ReadBit();
        bool isAssociative = reader.ReadBit();
        uint numPaths = reader.ReadPackedInt();
        if (numPaths > 10_000)
        {
            throw new DwgException($"HATCH path count ({numPaths}) exceeds safety cap.");
        }

        var loops = new List<DwgHatchLoop>((int)numPaths);
        for (uint p = 0; p < numPaths; p++)
        {
            uint pathFlag = reader.ReadPackedInt();
            var pts = new List<DwgPoint2D>();
            bool isClosed = true;

            if ((pathFlag & 2) == 0)
            {
                uint numEdges = reader.ReadPackedInt();
                if (numEdges > 100_000)
                {
                    throw new DwgException($"HATCH boundary edge count ({numEdges}) exceeds safety cap.");
                }

                for (uint e = 0; e < numEdges; e++)
                {
                    byte curveType = reader.ReadRawByte();
                    switch (curveType)
                    {
                        case 1: // LINE
                            AddEdgePoint(pts, new DwgPoint2D(reader.ReadRawDouble(), reader.ReadRawDouble()));
                            AddEdgePoint(pts, new DwgPoint2D(reader.ReadRawDouble(), reader.ReadRawDouble()));
                            break;
                        case 2: // CIRCULAR ARC
                        {
                            double cx = reader.ReadRawDouble();
                            double cy = reader.ReadRawDouble();
                            double r = reader.ReadPackedDouble();
                            double start = reader.ReadPackedDouble();
                            double end = reader.ReadPackedDouble();
                            bool ccw = reader.ReadBit();
                            AppendHatchCircularArc(pts, cx, cy, r, start, end, ccw);
                            break;
                        }
                        case 3: // ELLIPTICAL ARC
                        {
                            double cx = reader.ReadRawDouble();
                            double cy = reader.ReadRawDouble();
                            double mx = reader.ReadRawDouble();
                            double my = reader.ReadRawDouble();
                            double ratio = reader.ReadPackedDouble();
                            double start = reader.ReadPackedDouble();
                            double end = reader.ReadPackedDouble();
                            bool ccw = reader.ReadBit();
                            AppendHatchEllipticArc(pts, cx, cy, mx, my, ratio, start, end, ccw);
                            break;
                        }
                        case 4: // SPLINE
                        {
                            int degree = (int)reader.ReadPackedInt();
                            bool isRational = reader.ReadBit();
                            _ = reader.ReadBit(); // periodic
                            uint numKnots = reader.ReadPackedInt();
                            uint numCtrl = reader.ReadPackedInt();
                            if (numKnots > MaxPolylineVertices || numCtrl > MaxPolylineVertices)
                            {
                                throw new DwgException($"HATCH spline count ({numCtrl}) exceeds safety cap.");
                            }

                            var knots = new double[numKnots];
                            for (uint k = 0; k < numKnots; k++)
                            {
                                knots[k] = reader.ReadPackedDouble();
                            }

                            var ctrls = new (double X, double Y, double Z, double W)[numCtrl];
                            for (uint c = 0; c < numCtrl; c++)
                            {
                                double x = reader.ReadRawDouble();
                                double y = reader.ReadRawDouble();
                                double w = isRational ? reader.ReadPackedDouble() : 1.0;
                                ctrls[c] = (x, y, 0, w);
                            }

                            if (year >= 2010)
                            {
                                uint numFit = reader.ReadPackedInt();
                                for (uint f = 0; f < numFit && f < MaxPolylineVertices; f++)
                                {
                                    _ = reader.ReadRawDouble();
                                    _ = reader.ReadRawDouble();
                                }

                                if (numFit > 0)
                                {
                                    for (int t = 0; t < 4; t++)
                                    {
                                        _ = reader.ReadRawDouble();
                                    }
                                }
                            }

                            foreach (var sp in SplineEvaluator.Evaluate(degree, knots, ctrls, closed: false))
                            {
                                AddEdgePoint(pts, new DwgPoint2D(sp.X, sp.Y));
                            }

                            break;
                        }
                    }
                }
            }
            else
            {
                bool hasBulges = reader.ReadBit();
                isClosed = reader.ReadBit();
                uint numVerts = reader.ReadPackedInt();
                if (numVerts > MaxPolylineVertices)
                {
                    throw new DwgException($"HATCH polyline vertex count ({numVerts}) exceeds safety cap.");
                }

                var raw = new (double X, double Y, double Bulge)[numVerts];
                for (uint v = 0; v < numVerts; v++)
                {
                    double x = reader.ReadRawDouble();
                    double y = reader.ReadRawDouble();
                    double b = hasBulges ? reader.ReadPackedDouble() : 0.0;
                    raw[v] = (x, y, b);
                }

                int segs = isClosed ? (int)numVerts : Math.Max(0, (int)numVerts - 1);
                for (int i = 0; i < segs; i++)
                {
                    var a = raw[i];
                    var b = raw[(i + 1) % (int)numVerts];
                    AddEdgePoint(pts, new DwgPoint2D(a.X, a.Y));
                    if (Math.Abs(a.Bulge) >= BulgeArc.MinimumSampledBulge)
                    {
                        foreach (var point in BulgeArc.SampleInterior(new(a.X, a.Y), new(b.X, b.Y), a.Bulge))
                        {
                            AddEdgePoint(pts, point);
                        }
                    }
                }

                if (!isClosed && raw.Length > 0)
                {
                    AddEdgePoint(pts, new DwgPoint2D(raw[^1].X, raw[^1].Y));
                }
            }

            _ = reader.ReadPackedInt(); // num_boundary_handles (in handle stream)
            if (pts.Count >= 2)
            {
                loops.Add(new DwgHatchLoop { Flags = pathFlag, IsClosed = isClosed, Points = pts });
            }
        }

        int style = (int)reader.ReadPackedShort();
        _ = reader.ReadPackedShort(); // pattern_type
        double angle = 0;
        double scaleSpacing = 1.0;
        if (!isSolidFill)
        {
            angle = reader.ReadPackedDouble();
            scaleSpacing = reader.ReadPackedDouble();
        }

        hatch = new DwgHatchData
        {
            PatternName = string.IsNullOrEmpty(patternName) && isSolidFill ? "SOLID" : patternName,
            IsSolidFill = isSolidFill,
            IsGradient = isGradient,
            Gradient = gradient,
            IsAssociative = isAssociative,
            Style = style,
            Elevation = elevation,
            Extrusion = extrusion,
            AngleRadians = angle,
            ScaleSpacing = scaleSpacing,
            Loops = loops,
        };
        return (DwgEntityKind.Hatch, null, null);
    }

    private static void AddEdgePoint(List<DwgPoint2D> pts, DwgPoint2D pt)
    {
        if (pts.Count == 0 || Math.Abs(pts[^1].X - pt.X) > 1e-9 || Math.Abs(pts[^1].Y - pt.Y) > 1e-9)
        {
            pts.Add(pt);
        }
    }

    private static void AppendHatchCircularArc(
        List<DwgPoint2D> pts,
        double cx,
        double cy,
        double radius,
        double start,
        double end,
        bool ccw)
    {
        var (a0, span) = NormalizeHatchArc(ccw ? start : -start, ccw ? end : -end, ccw);
        int steps = Math.Clamp((int)Math.Ceiling(span / (Math.PI / 18)), 4, 128);
        for (int i = 0; i <= steps; i++)
        {
            double a = ccw ? a0 + span * i / steps : a0 - span * i / steps;
            AddEdgePoint(pts, new DwgPoint2D(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
        }
    }

    private static void AppendHatchEllipticArc(
        List<DwgPoint2D> pts,
        double cx,
        double cy,
        double mx,
        double my,
        double ratio,
        double start,
        double end,
        bool ccw)
    {
        double nx = -my * ratio, ny = mx * ratio;
        var (a0, span) = NormalizeHatchArc(start, end, ccw);
        int steps = Math.Clamp((int)Math.Ceiling(span / (Math.PI / 18)), 6, 128);
        for (int i = 0; i <= steps; i++)
        {
            double t = a0 + (ccw ? span : -span) * i / steps;
            double c = Math.Cos(t), s = Math.Sin(t);
            AddEdgePoint(pts, new DwgPoint2D(cx + mx * c + nx * s, cy + my * c + ny * s));
        }
    }

    private static (double Start, double Span) NormalizeHatchArc(double start, double end, bool ccw)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end))
        {
            throw new DwgException("HATCH arc angles must be finite.");
        }

        start %= Math.Tau;
        end %= Math.Tau;
        double span = (ccw ? end - start : start - end) % Math.Tau;
        return (start, span <= 0 ? span + Math.Tau : span);
    }
}
