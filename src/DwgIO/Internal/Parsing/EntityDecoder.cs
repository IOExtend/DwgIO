using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Decodes entity records: the common entity preamble followed by the
/// type-specific body for LINE, CIRCLE, ARC, POINT, LWPOLYLINE, ELLIPSE, SOLID, TRACE, 3DFACE, RAY, XLINE,
/// INSERT, MINSERT and BLOCK; other entity codes are reported by name only.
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
        short? LineWeight,
        EntityLinkPlacement Links = EntityLinkPlacement.None,
        uint? ObjectSizeBits = null,
        uint? Transparency = null);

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
    /// <param name="current">Current object records for checking legacy reference targets, when available.</param>
    internal static DwgEntity? Decode(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        out OwnedVertexList ownedVertexList,
        out bool ownerReadFailed,
        bool forceEntity = false,
        IReadOnlyDictionary<ulong, DwgLayerInfo>? layersByHandle = null,
        ushort codepage = 30,
        Action<string>? report = null,
        CurrentRecords? current = null)
    {
        ownedVertexList = default;
        ownerReadFailed = false;
        if (!forceEntity && !IsEntityCode(info.TypeCode))
        {
            return null;
        }

        byte[] record = stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
        var reader = new BitReaderMsb(record);
        var (common, handleStreamBits) = ReadEntityPreamble(reader, info, year, report);

        int objectDataEndBit = info.BitsLength * 8;
        bool handleStreamUnreadable = false;
        if (handleStreamBits > 0 && handleStreamBits <= (ulong)info.BitsLength * 8)
        {
            objectDataEndBit -= (int)handleStreamBits;
        }
        else
        {
            handleStreamUnreadable = true;
        }

        // Fixed-layout legacy primitives have an explicit end before their references. A stored size that does not
        // fit the record gives no body boundary, and bounding the body by the payload would read handles as geometry,
        // so such a record is undecodable.
        bool legacyPrimitive = year < 2000 && IsLegacyFixedPrimitive(info.TypeCode);
        bool legacyFace = legacyPrimitive && info.TypeCode == 0x1C;
        bool legacyPolyline = legacyPrimitive && info.TypeCode == 0x0F;
        bool legacyInsert = legacyPrimitive && info.TypeCode is 0x07 or 0x08;
        bool legacySurface = legacyPrimitive && info.TypeCode is (0x1C or 0x1F or 0x20);
        if (legacyPrimitive)
        {
            if (handleStreamUnreadable)
                throw new DwgException($"Entity {info.Handle:X}: invalid legacy {info.TypeName} object size.");
            reader.LimitTo(objectDataEndBit);
        }

        RecordStringStream? strings = null;
        RecordStringStream GetStrings() =>
            strings ??= RecordStringStream.Open(info, stream, year, codepage, handleStreamBits, reader.PositionBit, info.TypeName, record);
        bool legacySingleLineText = year < 2000 && info.TypeCode is >= 0x01 and <= 0x03;
        if (legacySingleLineText)
        {
            if (handleStreamUnreadable)
                throw new DwgException($"Entity {info.Handle:X}: invalid legacy {info.TypeName} object size.");
            reader.LimitTo(objectDataEndBit);
        }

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
        DwgLeaderData? leaderData = null;
        DwgMultiLeaderData? multiLeaderData = null;
        DwgPoint3D? polylineExtrusion = null;
        double legacyPolylineThickness = 0;
        DwgPoint2D? polylineDefaultWidths = null;
        DwgPoint2D? legacyVertex2dWidths = null;
        uint? polyline2dFlags = null;
        uint? polyline2dCurveType = null;
        byte? legacyVertex2dFlags = null;
        int? legacyVertex2dId = null;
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
        DwgMTextBackground? mtextBackground = null;
        byte faceInvisibleEdges = 0;
        bool polyline3dFitted = false;
        byte vertex3dFlags = 0;
        short[]? meshFields = null;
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
            0x0A => WithNoText(DecodeVertex2d(reader, year, objectDataEndBit, out legacyVertex2dWidths, out legacyVertex2dFlags,
                out legacyVertex2dId, handleStreamUnreadable, report)),
            0x0B => WithNoText(DecodeVertex3d(reader, objectDataEndBit, handleStreamUnreadable, out vertex3dFlags)),
            0x0C or 0x0D => WithNoText(DecodeVertex3d(reader, objectDataEndBit, handleStreamUnreadable, out vertex3dFlags)),
            0x0E => DecodePolyfaceFace(reader, GetStrings().BodyEndBit, out meshFields),
            0x0F => WithNoText(DecodePolyline2d(reader, year, objectDataEndBit, out polylineExtrusion, out legacyPolylineThickness, out polylineDefaultWidths,
                out polyline2dFlags, out polyline2dCurveType, out ownedVertexCount, out ownedVertexCountComplete)),
            0x10 => WithNoText(DecodePolyline3d(reader, year, objectDataEndBit, out ownedVertexCount, out polyline3dFitted)),
            0x11 => WithNoText(DecodeArc(reader, year, out circularExtrusion, out circularThickness)),
            0x12 => WithNoText(DecodeCircle(reader, year, out circularExtrusion, out circularThickness)),
            0x13 => WithNoText(DecodeLine(reader, year, out linePointExtrusion, out linePointThickness)),
            >= 0x14 and <= 0x1A => DecodeDimension(reader, GetStrings(), (DimensionVariant)info.TypeCode, year, out dimensionData),
            0x1B => WithNoText(DecodePoint(reader, year, out linePointExtrusion, out linePointThickness, out pointRotation)),
            0x1C => WithNoText(DecodeFace3d(reader, year, out faceInvisibleEdges)),
            0x1D => DecodePolyfaceMesh(reader, year, GetStrings().BodyEndBit, out meshFields, out ownedVertexCount),
            0x1E => DecodePolygonMesh(reader, year, GetStrings().BodyEndBit, out meshFields, out ownedVertexCount),
            0x1F or 0x20 => WithNoText(DecodeSolidOrTrace(reader, year, out solidExtrusion, out solidThickness)),
            0x22 => DecodeViewport(reader, year, out viewportData, out frozenViewportLayerCount),
            0x23 => WithNoText(DecodeEllipse(reader, GetStrings().BodyEndBit)),
            0x24 => WithNoText(DecodeSpline(reader, year, GetStrings().BodyEndBit, out splineData)),
            0x28 or 0x29 => WithNoText(DecodeRayOrXLine(reader, info.TypeCode == 0x28 ? DwgEntityKind.Ray : DwgEntityKind.XLine)),
            0x2C => DecodeMText(reader, GetStrings(), year, out mtextXAxis, out mtextExtrusion, out mtextLayout, out mtextBackground, report),
            0x2D => WithNoText(DecodeLeader(reader, GetStrings(), year, report, out leaderData)),
            0x4D => WithNoText(DecodeLwPolyline(reader, year, objectDataEndBit, report, out polylineExtrusion, out lwPolylineAppearance,
                () => handleStreamUnreadable ? -1 : GetStrings().BodyEndBit)),
            0x4E => DecodeHatch(reader, GetStrings(), year, report, out hatchData),
            >= 500 when info.ClassName == MultiLeaderClass => DecodeMultiLeader(reader, GetStrings(), year, out multiLeaderData),
            >= 500 when info.ClassName == ArcDimensionClass =>
                DecodeDimension(reader, GetStrings(), DimensionVariant.ArcLength, year, out dimensionData),
            _ => null,
        };
        if (legacySingleLineText)
        {
            EnsureBodyEnd(reader, objectDataEndBit, info.TypeName);
        }

        // A fixed legacy primitive must end exactly at its stored boundary. Geometry can survive an overstated
        // size, but then the handle stream position is unknown, so no reference (owner, layer) is read.
        bool legacyBoundaryUnverified = legacyPrimitive && reader.PositionBit != objectDataEndBit;
        if (legacyBoundaryUnverified)
        {
            report?.Invoke($"{info.TypeName} body ends at bit {reader.PositionBit}, but its stored size ends at bit {objectDataEndBit}; its references, including the layer, were not read.");
        }

        // SEQEND and VERTEX_3D bodies are always read to their end, so their references cannot start earlier.
        var handles = HandleStreamReader.Open(
            record, info.Handle, legacyBoundaryUnverified ? 0 : handleStreamBits,
            info.TypeCode is 0x06 or 0x0B ? reader.PositionBit : 0);
        var commonHandles = EntityHandles.Read(handles, new EntityHandleFlags
        {
            EntityMode = (byte)common.EntityMode,
            ReactorCount = common.ReactorCount,
            HasExtensionDictionary = !common.NoXDictionary,
            HasBookColor = common.HasBookColor,
            Links = common.Links,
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
        // A legacy surface whose common references did not all read cleanly may have been shifted; none of its
        // references, including the layer, can be trusted.
        bool legacyFaceReferencesInvalid = legacyFace && !AreLegacyFaceReferencesValid(commonHandles, handles);
        bool legacySurfaceReferencesInvalid = legacySurface && (!commonHandles.IsComplete || legacyFaceReferencesInvalid);
        bool legacyPolylineCommonInvalid = legacyPolyline
            && !HaveValidLegacyPolylineCommonReferences(commonHandles, info.Handle, stream, year, current);
        bool legacyInsertCommonInvalid = legacyInsert
            && !HaveValidLegacyPolylineCommonReferences(commonHandles, info.Handle, stream, year, current, requireKnownDictionary: true);
        ulong? legacyInsertBlock = null;
        StoredSequence? legacyInsertSequence = null;
        ulong? legacyInsertEnd = null;
        bool legacyInsertTailInvalid = false;
        if (legacyInsert && !legacyInsertCommonInvalid)
        {
            legacyInsertTailInvalid = !TryReadLegacyInsertReferences(handles, insertData!.HasAttributes, current, info.Handle, stream, year, codepage,
                requireKnownTargets: commonHandles.Layer is { IsNull: true },
                out legacyInsertBlock, out legacyInsertSequence, out legacyInsertEnd, report);
            // An apparent null layer plus an unverified tail may be a shifted reference stream.
            if (legacyInsertTailInvalid && commonHandles.Layer is { IsNull: true })
            {
                legacyInsertCommonInvalid = true;
                legacyInsertBlock = null;
                legacyInsertSequence = null;
                legacyInsertEnd = null;
            }
        }
        StoredSequence? legacyPolylineSequence = null;
        ulong? legacyPolylineSeqEnd = null;
        if (legacyPolyline && !legacyPolylineCommonInvalid)
        {
            // Complete common references fix the owner and layer; an unexpected or incomplete tail only withholds
            // the stored sequence, so the vertices still assemble in record order.
            _ = TryReadLegacyPolylineSequence(handles, out legacyPolylineSequence, out legacyPolylineSeqEnd);
        }
        if (legacySurfaceReferencesInvalid || legacyPolylineCommonInvalid || legacyInsertCommonInvalid)
        {
            layerHandle = null;
            if (legacyFace || legacyPolyline || legacyInsert) ownerReadFailed = true;
        }
        // For a legacy primitive or single-line text, a layer reference that was not reached or has an unassigned code
        // leaves its layer unknown; a stored null is the default layer, not an unknown one. A legacy surface also needs
        // every expected common reference read completely. Other entities keep their layer as before.
        bool layerReadFailed = (legacyPrimitive || legacySingleLineText)
            && (commonHandles.Layer is null or { IsInvalid: true } || legacySurfaceReferencesInvalid
                || legacyPolylineCommonInvalid || legacyInsertCommonInvalid);
        bool layerUnread = legacyBoundaryUnverified || layerReadFailed;
        if (layerReadFailed && legacySingleLineText)
        {
            report?.Invoke(commonHandles.Layer is { } invalidLayer
                ? $"The layer reference is invalid (code {invalidLayer.Code:X})."
                : "The layer reference was not read completely.");
        }
        else if ((legacyPolylineCommonInvalid || legacyInsertCommonInvalid) && !legacyBoundaryUnverified)
        {
            report?.Invoke($"{info.TypeName} common handle references were not read completely or are invalid; its owner and layer are unknown.");
        }
        else if (legacySurfaceReferencesInvalid && !legacyBoundaryUnverified)
        {
            report?.Invoke($"{info.TypeName} common handle references were not read completely"
                + (legacyFace ? " or are invalid" : "") + "; its layer is unknown.");
        }
        else if (layerReadFailed && !legacyBoundaryUnverified)
        {
            report?.Invoke($"{info.TypeName} layer reference was not read or has an unassigned code; its layer is unknown.");
        }

        ulong? blockHeaderHandle = ReadTypeSpecificHandles(
            handles, commonHandles.IsComplete && !legacyPolyline && !legacyInsert, info.TypeCode, year, viewportData, frozenViewportLayerCount,
            dimensionData, hatchData, leaderData, multiLeaderData, report, hasAttributes: insertData?.HasAttributes ?? false,
            ownedAttributeCount, ownedVertexCount, ownedVertexCountComplete,
            out var ownedAttributeHandles, out bool hasCompleteAttributeList, out var seqEndHandle, out ownedVertexList, out ulong? textStyleHandle,
            out var storedSequence);
        if (legacyPolyline)
        {
            storedSequence = legacyPolylineSequence;
            seqEndHandle = legacyPolylineSeqEnd;
        }
        if (legacyInsert)
        {
            blockHeaderHandle = legacyInsertBlock;
            storedSequence = legacyInsertSequence;
            seqEndHandle = legacyInsertEnd;
            if (legacyInsertTailInvalid && !legacyInsertCommonInvalid)
                report?.Invoke($"{info.TypeName} block and attribute references were not read completely or are invalid.");
        }
        ReportMissingBoundaryHandles(hatchData, report);
        DwgLayerInfo? layer = layerHandle is ulong lh && layersByHandle is not null && layersByHandle.TryGetValue(lh, out var resolved)
            ? resolved
            : null;
        // With a layer table, a readable nonzero target that is not a layer is a missing reference, not the stored null
        // that defaults to layer 0. Without one, the reader cannot judge it; DXF writers still require the layer.
        if (legacySingleLineText && layersByHandle is not null && layerHandle is not (null or 0) && layer is null)
        {
            report?.Invoke($"The layer reference {layerHandle:X} does not resolve to a layer.");
        }

        return new DwgEntity
        {
            Handle = info.Handle,
            StreamOffset = info.StreamOffset,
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
            LegacyVertex2dId = legacyVertex2dId,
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
            MTextBackground = mtextBackground,
            FaceInvisibleEdges = faceInvisibleEdges,
            Vertex3dFlags = vertex3dFlags,
            MeshFields = meshFields,
            Text = body?.text,
            ColorIndex = common.ColorIndex,
            TrueColorRgb = common.TrueColorRgb,
            Transparency = common.Transparency,
            ColorBookHandle = commonHandles.BookColor?.TargetOrNull,
            LineTypeScale = common.LineTypeScale,
            LineWeight = common.LineWeight,
            IsInvisible = common.IsInvisible,
            IsModelSpace = common.EntityMode == 2,
            CommonHandles = commonHandles,
            HasVerifiedNullOwner = !ownerReadFailed
                && commonHandles.Owner is { IsNull: true, IsInvalid: false, Kind: HandleReferenceKind.SoftPointer },
            OwnerHandle = legacyFaceReferencesInvalid || legacyPolylineCommonInvalid || legacyInsertCommonInvalid
                ? null : commonHandles.Owner?.TargetOrNull,
            BlockHeaderHandle = blockHeaderHandle,
            OwnedAttributeHandles = ownedAttributeHandles,
            HasCompleteAttributeList = hasCompleteAttributeList,
            SeqEndHandle = seqEndHandle,
            StoredSequence = storedSequence,
            TextStyleHandle = textStyleHandle,
            Insert = insertData,
            BlockName = blockName,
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
            LayerUnread = layerUnread,
        };
    }

    private static (CommonEntityData Common, ulong HandleStreamBits) ReadEntityPreamble(BitReaderMsb reader, DwgObjectInfo info, int year,
        Action<string>? report = null)
    {
        int recordBits = info.BitsLength * 8;
        ulong handleStreamBits = ObjectRecordPreamble.ReadUpToHandle(reader, year, recordBits);
        var common = ReadCommonEntityData(reader, year, info.Handle, report);
        if (common.ObjectSizeBits is uint objectSizeBits)
        {
            handleStreamBits = ObjectRecordPreamble.HandleStreamBits(objectSizeBits, recordBits);
        }

        return (common, handleStreamBits);
    }

    /// <summary>Reads the entity mode and the explicit owner of mode 0, verifying the body boundary where required.</summary>
    internal static (uint EntityMode, ulong? Owner) ReadOwner(DwgObjectInfo info, byte[] stream, int year, CurrentRecords? current = null,
        ushort codepage = 30)
    {
        byte[] record = stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
        var reader = new BitReaderMsb(record);
        var (common, handleStreamBits) = ReadEntityPreamble(reader, info, year);
        DwgInsertData? legacyInsertData = null;
        if (year < 2000 && (IsLegacyFixedPrimitive(info.TypeCode) || info.TypeCode is 0x04 or 0x05))
        {
            // A shifted boundary can point into the common handles instead of at the owner.
            int recordBits = info.BitsLength * 8;
            if (handleStreamBits == 0 || handleStreamBits > (ulong)recordBits)
                throw new DwgException($"Entity {info.Handle:X}: invalid legacy {info.TypeName} object size.");
            int end = recordBits - (int)handleStreamBits;
            reader.LimitTo(end);
            if (info.TypeCode == 0x04)
                _ = DecodeBlock(reader, RecordStringStream.Open(info, stream, year, codepage, handleStreamBits,
                    reader.PositionBit, info.TypeName), year, out _);
            else if (info.TypeCode is 0x1F or 0x20)
                _ = DecodeSolidOrTrace(reader, year, out _, out _);
            else if (info.TypeCode == 0x1C)
                _ = DecodeFace3d(reader, year, out _);
            else if (info.TypeCode == 0x0F)
                _ = DecodePolyline2d(reader, year, end, out _, out _, out _, out _, out _, out _, out _);
            else if (info.TypeCode is 0x07 or 0x08)
                _ = DecodeInsert(reader, year, info.TypeCode == 0x08, out legacyInsertData, out _);
            else if (info.TypeCode != 0x05) // ENDBLK has no type-specific fields.
                for (int i = 0; i < LegacyPrimitiveDoubleCount(info.TypeCode); i++) _ = reader.ReadPackedDouble();
            if (reader.PositionBit != end)
                throw new DwgException($"Entity {info.Handle:X}: legacy {info.TypeName} object size does not match its body.");
        }
        if (year < 2000 && info.TypeCode is 0x04 or 0x05 or 0x07 or 0x08 or 0x0F or 0x1C)
        {
            // The geometry boundary alone does not prove that the following references are intact.
            var legacyHandles = HandleStreamReader.Open(record, info.Handle, handleStreamBits, reader.PositionBit);
            var flags = new EntityHandleFlags
            {
                EntityMode = (byte)common.EntityMode, ReactorCount = common.ReactorCount,
                HasExtensionDictionary = !common.NoXDictionary, Links = common.Links,
                Linetype = (EntityPropertySource)common.LineTypeFlags,
            };
            var references = EntityHandles.Read(legacyHandles, flags);
            bool valid;
            if (info.TypeCode is 0x04 or 0x05)
            {
                valid = AreLegacyDelimiterReferencesValid(references, legacyHandles);
                if (!valid && flags is { Linetype: EntityPropertySource.ByLayer, Links: EntityLinkPlacement.AfterLinetype }
                    && current is not null)
                {
                    // Some R14 writers store a linetype pointer even with BYLAYER. Only accept this layout
                    // when that extra pointer resolves to a linetype and both following links are framed.
                    legacyHandles = HandleStreamReader.Open(record, info.Handle, handleStreamBits, reader.PositionBit);
                    references = EntityHandles.Read(legacyHandles, flags with { Linetype = EntityPropertySource.Handle });
                    valid = AreLegacyDelimiterReferencesValid(references, legacyHandles)
                        && references.Linetype?.TargetOrNull is ulong linetype
                        && current.TryGetValue(linetype, out var target) && target.TypeName == "LTYPE";
                }
            }
            else
            {
                valid = info.TypeCode == 0x1C
                    ? AreLegacyFaceReferencesValid(references, legacyHandles)
                    : HaveValidLegacyPolylineCommonReferences(references, info.Handle, stream, year, current,
                        requireKnownDictionary: legacyInsertData is not null);
            }
            if (valid && legacyInsertData is not null && references.Layer is { IsNull: true })
                valid = TryReadLegacyInsertReferences(legacyHandles, legacyInsertData.HasAttributes, current, info.Handle, stream, year, codepage,
                    requireKnownTargets: true, out _, out _, out _);
            if (valid && legacyInsertData is { HasAttributes: true } && references.Layer is { IsNull: true }
                && current is not null
                && current.HasLegacySequenceConflict(info.Handle, () => FindLegacySequenceConflicts(current, stream, year, codepage)))
                valid = false;
            if (!valid)
                throw new DwgException(info.TypeCode == 0x1C
                    ? $"Entity {info.Handle:X}: incomplete or invalid legacy 3DFACE common handles."
                    : $"Entity {info.Handle:X}: incomplete or invalid legacy {info.TypeName} common handles.");
            return (common.EntityMode, references.Owner?.TargetOrNull);
        }

        if (common.EntityMode != 0)
        {
            return (common.EntityMode, null);
        }

        var handles = HandleStreamReader.Open(record, info.Handle, handleStreamBits, reader.PositionBit);
        return (0, handles.IsAvailable ? handles.Read(HandleReferenceKind.SoftPointer).TargetOrNull : null);
    }

    // Owner-only recovery can precede final linking. Check competing complete claims from the same current
    // inventory once, rather than accepting a null layer on a sequence the document linker would reject.
    private static HashSet<ulong> FindLegacySequenceConflicts(CurrentRecords current, byte[] stream, int year, ushort codepage)
    {
        var entities = new Dictionary<ulong, DwgEntity>();
        var ends = new Dictionary<ulong, ulong?>();
        foreach (var record in current.Values)
        {
            if (record.TypeCode is not (0x02 or 0x06 or 0x07 or 0x08 or >= 0x0A and <= 0x10 or 0x1D or 0x1E))
                continue;
            try
            {
                if (Decode(record, stream, year, out _, out bool ownerFailed, codepage: codepage, current: current) is { } entity)
                {
                    entities[record.Handle] = entity;
                    if (record.TypeCode == 0x06 && !ownerFailed) ends[record.Handle] = entity.OwnerHandle;
                }
            }
            catch (Exception ex) when (DwgDocument.IsParseFailure(ex))
            {
                // The final linker will not see an undecodable record as part of a complete sequence either.
            }
        }

        var claims = new Dictionary<ulong, ulong>();
        var conflicts = new HashSet<ulong>();
        foreach (var owner in entities.Values)
        {
            if (!EntitySequence.TryFollowStored(owner, entities, ends, year, out var members)) continue;
            Claim(owner.SeqEndHandle!.Value);
            foreach (ulong member in members) Claim(member);

            void Claim(ulong member)
            {
                if (!claims.TryAdd(member, owner.Handle) && claims[member] != owner.Handle)
                {
                    conflicts.Add(claims[member]);
                    conflicts.Add(owner.Handle);
                }
            }
        }

        return conflicts;
    }

    // R13/R14 3DFACE has no type-specific handles. A complete set of common references of the expected kinds
    // must consume the stream except for the final (less than one byte) alignment padding.
    private static bool AreLegacyFaceReferencesValid(EntityHandles references, HandleStreamReader handles) =>
        HaveValidLegacyCommonReferences(references) && handles.MaxRemaining == 0;

    private static bool AreLegacyDelimiterReferencesValid(EntityHandles references, HandleStreamReader handles) =>
        HaveValidLegacyCommonReferences(references) && handles.MaxRemaining == 0
        && HaveExpectedKind(references.Linetype, HandleReferenceKind.HardPointer)
        && HaveExpectedKind(references.PreviousEntity, HandleReferenceKind.SoftPointer)
        && HaveExpectedKind(references.NextEntity, HandleReferenceKind.SoftPointer);

    private static bool HaveValidLegacyPolylineCommonReferences(EntityHandles references,
        ulong entityHandle, byte[] stream, int year, CurrentRecords? current, bool requireKnownDictionary = false)
    {
        if (!HaveValidLegacyCommonReferences(references)) return false;
        if (references.ExtensionDictionary?.TargetOrNull is not ulong target)
            return !requireKnownDictionary || current is null || !current.HasLegacyDictionaryBacklink(entityHandle, stream, year);

        // A shifted stream can preserve the reference kinds and appear to name another dictionary and layer.
        // A legacy insert and a polyline with a stored null layer require positive confirmation from the
        // dictionary's backlink. Preserve the previous polyline rule for an explicit layer.
        bool layerIsNull = references.Layer is { IsNull: true };
        if (current is null) return !layerIsNull;
        if (!current.TryGetValue(target, out var record)) return !layerIsNull && !requireKnownDictionary;
        if (!SymbolTableParser.IsDictionary(record)) return false;
        if (!layerIsNull && !requireKnownDictionary) return true;
        try
        {
            var common = ObjectRecord.Open(record, stream, year, codepage: 0).CommonHandles;
            return common.IsComplete && common.Owner is { IsInvalid: false, Target: var owner }
                && owner == entityHandle;
        }
        catch (DwgException)
        {
            return false;
        }
    }

    private static bool HaveValidLegacyCommonReferences(EntityHandles references) =>
        references.IsComplete && references.IsOwnerKnown
        && HaveExpectedKind(references.Owner, HandleReferenceKind.SoftPointer)
        && references.Reactors.All(reference => HaveExpectedKind(reference, HandleReferenceKind.SoftPointer))
        && HaveExpectedKind(references.ExtensionDictionary, HandleReferenceKind.HardOwner)
        && references.Layer is { IsInvalid: false } layer
        && HaveExpectedKind(layer, HandleReferenceKind.HardPointer)
        // Stored after the layer, so their kind says nothing about it: some R14 writers put an extra linetype pointer here.
        && references.Linetype is not { IsInvalid: true }
        && references.PreviousEntity is not { IsInvalid: true }
        && references.NextEntity is not { IsInvalid: true };

    // A wrong code kind is still an assigned code: on a shifted or incomplete stream another field's reference
    // can land in a slot and pass the invalid-code checks. Absent optional fields have no reference to check.
    private static bool HaveExpectedKind(HandleReference? reference, HandleReferenceKind kind) =>
        reference is null || (!reference.Value.IsInvalid && reference.Value.Kind == kind);

    // R13/R14 POLYLINE_2D adds the first vertex, last vertex, and SEQEND after the common handles.
    // All three fields must consume the stream so another reference layout cannot be mistaken for the sequence.
    private static bool TryReadLegacyPolylineSequence(HandleStreamReader handles,
        out StoredSequence? sequence, out ulong? seqEndHandle)
    {
        sequence = null;
        seqEndHandle = null;
        try
        {
            var first = handles.Read(HandleReferenceKind.SoftPointer);
            var last = handles.Read(HandleReferenceKind.SoftPointer);
            var end = handles.Read();
            if (first.IsInvalid || last.IsInvalid || end.IsInvalid || end.IsNull || handles.MaxRemaining != 0)
                return false;
            sequence = new StoredSequence(first.TargetOrNull, last.TargetOrNull);
            seqEndHandle = end.Target;
            return true;
        }
        catch (DwgException)
        {
            return false;
        }
    }

    // The R13/R14 block reference is followed by three attribute references only if the attribute bit is set.
    // A surplus linetype pointer or an incomplete sequence must not be mistaken for a block or an attribute.
    private static bool TryReadLegacyInsertReferences(HandleStreamReader handles, bool hasAttributes,
        CurrentRecords? current, ulong insertHandle, byte[] stream, int year, ushort codepage,
        bool requireKnownTargets, out ulong? blockHeaderHandle, out StoredSequence? sequence,
        out ulong? seqEndHandle, Action<string>? report = null)
    {
        blockHeaderHandle = null;
        sequence = null;
        seqEndHandle = null;
        try
        {
            var block = handles.Read(HandleReferenceKind.HardPointer);
            if (!HaveExpectedKind(block, HandleReferenceKind.HardPointer) || block.IsNull)
                return false;
            bool knownBlock = current is null || (current.TryGetValue(block.Target, out var target) && target.TypeCode == 0x31);
            if (!knownBlock)
                report?.Invoke($"The block reference {block.Target:X} does not resolve to a BLOCK_RECORD.");

            StoredSequence? attributeSequence = null;
            ulong? terminator = null;
            if (hasAttributes)
            {
                var first = handles.Read(HandleReferenceKind.SoftPointer);
                var last = handles.Read(HandleReferenceKind.SoftPointer);
                var end = handles.Read(HandleReferenceKind.HardOwner);
                if (!HaveExpectedKind(first, HandleReferenceKind.SoftPointer)
                    || !HaveExpectedKind(last, HandleReferenceKind.SoftPointer)
                    || !HaveExpectedKind(end, HandleReferenceKind.HardOwner) || first.IsNull || last.IsNull || end.IsNull
                    || !MatchesTarget(first, 0x02) || !MatchesTarget(last, 0x02) || !MatchesTarget(end, 0x06))
                    return false;
                attributeSequence = new StoredSequence(first.TargetOrNull, last.TargetOrNull);
                terminator = end.Target;
            }

            if (handles.MaxRemaining != 0)
                return false;

            if (requireKnownTargets && current is not null && attributeSequence is { First: ulong firstHandle, Last: ulong lastHandle }
                && terminator is ulong endHandle
                && !ValidateAttributeChain(firstHandle, lastHandle, endHandle))
                return false;

            // A fully framed attribute tail is independent of the block target. The linker can recover
            // its ownership even when the otherwise well-formed block pointer does not resolve.
            blockHeaderHandle = knownBlock ? block.Target : null;
            sequence = attributeSequence;
            seqEndHandle = terminator;
            // An explicitly stored layer does not need the block target to verify its identity. A missing
            // target already has its own precise diagnostic; only an unread tail needs the general one.
            return knownBlock || !requireKnownTargets;
        }
        catch (DwgException)
        {
            return false;
        }

        bool MatchesTarget(HandleReference reference, ushort expectedType) =>
            current is null || (current.TryGetValue(reference.Target, out var record)
                ? record.TypeCode == expectedType : !requireKnownTargets);

        // A stored null layer is only verified by an attribute tail the existing sequence rules can actually
        // follow, not simply by plausible record types. Use the same check for the owner-only reader.
        bool ValidateAttributeChain(ulong first, ulong last, ulong end)
        {
            var terminator = ReadChild(end, 0x06);
            return terminator is not null && EntitySequence.IsLegacyInsertTerminator(terminator, insertHandle)
                && EntitySequence.TryFollow(first, last, handle => ReadChild(handle, 0x02),
                    child => EntitySequence.IsOwnedBy(child, insertHandle), out _);
        }

        DwgEntity? ReadChild(ulong handle, ushort type)
        {
            if (current is null || !current.TryGetValue(handle, out var record) || record.TypeCode != type)
                return null;
            try
            {
                var child = Decode(record, stream, year, out _, out bool ownerFailed, codepage: codepage, current: current);
                return ownerFailed ? null : child;
            }
            catch (Exception ex) when (DwgDocument.IsParseFailure(ex))
            {
                return null;
            }
        }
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
        bool hasAttributes,
        uint ownedAttributeCount,
        uint ownedVertexCount,
        bool ownedVertexCountComplete,
        out ulong[]? ownedAttributeHandles,
        out bool hasCompleteAttributeList,
        out ulong? seqEndHandle,
        out OwnedVertexList ownedVertexList,
        out ulong? textStyleHandle,
        out StoredSequence? storedSequence)
    {
        ownedAttributeHandles = null;
        hasCompleteAttributeList = false;
        textStyleHandle = null;
        seqEndHandle = null;
        storedSequence = null;
        ownedVertexList = typeCode is 0x10 or 0x1D or 0x1E
            ? new(null, 0, Failed: true)
            : default;
        ulong? blockHeaderHandle = null;
        bool legacySingleLineText = year < 2000 && typeCode is 0x01 or 0x02 or 0x03;
        if (!commonHandlesComplete)
        {
            if (leader is not null || multiLeader is not null)
            {
                report?.Invoke(
                    "The leader's references were not read completely: the common entity references were not read completely.");
            }
            else if (legacySingleLineText)
            {
                report?.Invoke("The text-style reference was not reached because the common entity references are incomplete.");
            }

            return null;
        }

        try
        {
            if (typeCode is 0x07 or 0x08)
            {
                ReadInsertHandles(handles, year, hasAttributes, ownedAttributeCount, ref blockHeaderHandle, ref ownedAttributeHandles,
                    ref hasCompleteAttributeList, ref seqEndHandle, ref storedSequence);
            }
            else if (typeCode is 0x0F or 0x10 or 0x1D or 0x1E)
            {
                if (year >= 2004)
                {
                    ReadPolylineHandles(handles, ownedVertexCount, ownedVertexCountComplete, ref ownedVertexList);
                }
                else
                {
                    ReadStoredSequence(handles, ref storedSequence, ref seqEndHandle);
                }
            }
            else if (typeCode is 0x01 or 0x02 or 0x03 or 0x2C)
            {
                var style = handles.Read(HandleReferenceKind.HardPointer);
                if (legacySingleLineText && style.IsInvalid)
                {
                    report?.Invoke($"The text-style reference is invalid (code {style.Code:X}).");
                }
                else
                {
                    textStyleHandle = style.TargetOrNull;
                }
            }
            else if (dimension is not null)
            {
                ReadDimensionHandles(handles, dimension, ref blockHeaderHandle);
            }
            else if (leader is not null)
            {
                ReadLeaderHandles(handles, leader, report);
            }
            else if (multiLeader is not null)
            {
                ReadMultiLeaderHandles(handles, multiLeader, year, report);
            }
            else if (hatch is not null)
            {
                ReadHatchHandles(handles, hatch);
            }
            else if (viewport is not null)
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
            else if (legacySingleLineText)
            {
                report?.Invoke($"The text-style reference was not read completely: {ex.Message}");
            }
        }

        return blockHeaderHandle;
    }

    private static void ReadInsertHandles(HandleStreamReader handles, int year, bool hasAttributes, uint ownedAttributeCount,
        ref ulong? blockHeaderHandle, ref ulong[]? ownedAttributeHandles, ref bool hasCompleteAttributeList, ref ulong? seqEndHandle,
        ref StoredSequence? storedSequence)
    {
        blockHeaderHandle = handles.Read(HandleReferenceKind.HardPointer).TargetOrNull;

        // ODA INSERT/MINSERT: before R2004 the BLOCK_RECORD reference is followed by the first and the last ATTRIB,
        // from R2004 by one handle per owned ATTRIB. SEQEND comes next in both.
        if (hasAttributes && year < 2004)
        {
            ReadStoredSequence(handles, ref storedSequence, ref seqEndHandle);
        }

        if (hasAttributes && year >= 2004 && ownedAttributeCount < handles.MaxRemaining)
        {
            ulong[] attributes = new ulong[ownedAttributeCount];
            bool complete = true;
            for (int i = 0; i < attributes.Length; i++)
            {
                var reference = handles.Read(HandleReferenceKind.HardOwner);
                attributes[i] = reference.Target;
                complete &= !reference.IsInvalid && !reference.IsNull;
            }
            seqEndHandle = handles.Read().TargetOrNull;
            ownedAttributeHandles = attributes; // only after SEQEND: don't publish a truncated list.
            hasCompleteAttributeList = complete && seqEndHandle.HasValue;
        }
    }

    /// <summary>Reads the first and last owned record and the SEQEND, as releases before R2004 store them.</summary>
    private static void ReadStoredSequence(HandleStreamReader handles, ref StoredSequence? storedSequence, ref ulong? seqEndHandle)
    {
        var first = handles.Read(HandleReferenceKind.SoftPointer);
        var last = handles.Read(HandleReferenceKind.SoftPointer);
        seqEndHandle = handles.Read().TargetOrNull;
        if (!first.IsInvalid && !last.IsInvalid)
        {
            storedSequence = new(first.TargetOrNull, last.TargetOrNull);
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
    /// field. The releases that store each field are those of ODA 20.2 and 20.4.1.
    /// </summary>
    internal static CommonEntityData ReadCommonEntityData(BitReaderMsb reader, int year, ulong handle,
        Action<string>? report = null)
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

        // R13 and R14 store the object size here, R2000 to R2007 right after the object type.
        uint? objectSizeBits = year < 2000 ? reader.ReadRawUInt32() : null;
        uint entityMode = reader.ReadTwoBits();
        uint reactorCount = reader.ReadPackedInt();
        // Without the flag (before R2004) the extension dictionary reference is always stored.
        bool noXdic = year >= 2004 && reader.ReadBit();
        if (year >= 2013)
        {
            reader.ReadBit(); // has AcDs binary data
        }

        uint ltypeFlags = 0;
        if (year < 2000)
        {
            // R13 and R14 only tell BYLAYER from a stored reference; BYBLOCK and CONTINUOUS are references too.
            ltypeFlags = (uint)(reader.ReadBit() ? EntityPropertySource.ByLayer : EntityPropertySource.Handle);
        }

        var links = EntityLinkPlacement.None;
        if (year < 2004 && !reader.ReadBit())
        {
            links = year < 2000 ? EntityLinkPlacement.AfterLinetype : EntityLinkPlacement.BeforeLayer;
        }

        uint colorValue = reader.ReadPackedShort();
        int colorIndex = (int)(colorValue & 0x1FF);
        if (year < 2004)
        {
            colorValue = 0; // a plain colour index; the flags below came with R2004
        }

        // ODA 2.11: ENC flags are independent of the nine-bit ACI. A book colour uses
        // a handle instead of inline RGB, even though the complex-colour bit is also set.
        bool hasBookColor = (colorValue & 0x4000) != 0;
        uint? trueColorRgb = null;
        if (!hasBookColor && (colorValue & 0x8000) != 0)
        {
            trueColorRgb = reader.ReadPackedInt() & 0x00FFFFFF;
        }

        uint? transparency = null;
        if ((colorValue & 0x2000) != 0)
        {
            // The generic packed reader treats both 10 and 11 as zero. Only 10 is a valid zero tag.
            int start = reader.PositionBit;
            if (reader.ReadTwoBits() == 3)
            {
                report?.Invoke($"Entity {handle:X}: reserved transparency tag 11; transparency omitted.");
            }
            else
            {
                reader.SeekBit(start);
                transparency = reader.ReadPackedInt();
            }
        }

        // ENC has no inline colour-name strings; those belong to CMC.
        double lineTypeScale = reader.ReadPackedDouble();
        if (year >= 2000)
        {
            ltypeFlags = reader.ReadTwoBits();
        }

        uint materialFlags = 0;
        if (year >= 2007)
        {
            materialFlags = reader.ReadTwoBits(); // material flags (R2007+)
            reader.ReadRawByte(); // shadow flags (R2007+)
        }

        // ODA 20.4.1 lists the plot-style flags right after the linetype flags. Observed R2010, R2013 and
        // R2018 records store them after the shadow flags; both orders take the same number of bits.
        uint plotFlags = year >= 2000 ? reader.ReadTwoBits() : 0; // plot-style flags (R2000+)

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
        short? lineWeight = year >= 2000 ? LayerParser.DecodeEntityLineWeight(reader.ReadRawByte()) : null; // R2000+

        return new CommonEntityData(entityMode, reactorCount, noXdic, colorIndex, hasBookColor, trueColorRgb,
            lineTypeScale, ltypeFlags, plotFlags, materialFlags, hasFullVisualStyle, hasFaceVisualStyle,
            hasEdgeVisualStyle, isInvisible, lineWeight, links, objectSizeBits, transparency);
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
        // R13/R14 store every field explicitly. The omission flags and default-relative alignment are R2000+.
        bool legacy = year < 2000;
        byte dataFlags = legacy ? (byte)0 : reader.ReadRawByte();
        double elevation = (dataFlags & 0x01) == 0 ? Scalar() : 0.0;
        double insX = reader.ReadRawDouble();
        double insY = reader.ReadRawDouble();
        bool hasAlign = (dataFlags & 0x02) == 0;
        double alignX = legacy ? reader.ReadRawDouble() : hasAlign ? reader.ReadDoubleWithDefault(insX) : insX;
        double alignY = legacy ? reader.ReadRawDouble() : hasAlign ? reader.ReadDoubleWithDefault(insY) : insY;

        DwgPoint3D normal;
        if (legacy)
        {
            normal = ReadPackedPoint3d(reader);
        }
        else
        {
            var direction = ReadExtrusion(reader);
            normal = new DwgPoint3D(direction[0], direction[1], direction[2]);
        }
        extrusion = normal == new DwgPoint3D(0, 0, 1) ? null : normal;
        double thickness = legacy ? reader.ReadPackedDouble() : ReadThickness(reader);
        double oblique = (dataFlags & 0x04) == 0 ? Scalar() : 0.0;
        double rotation = (dataFlags & 0x08) == 0 ? Scalar() : 0.0;
        double height = Scalar();
        double widthFactor = (dataFlags & 0x10) == 0 ? Scalar() : 1.0;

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

        double Scalar() => legacy ? reader.ReadPackedDouble() : reader.ReadRawDouble();
    }

    private static (DwgEntityKind, double[], string) DecodeMText(BitReaderMsb reader, RecordStringStream strings, int year,
        out DwgPoint3D? xAxis, out DwgPoint3D? extrusion, out DwgMTextLayout? layout, out DwgMTextBackground? background,
        Action<string>? report = null, bool embedded = false)
    {
        int bodyEndBit = strings.BodyEndBit;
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
        background = null;
        if (year >= 2004)
        {
            // Bit 1 is a background fill; bit 16 is a text frame (R2018+), which stores the same fields.
            // Bit 2 is the drawing-window mode, which may be stored without those fields.
            if (!TryReadPackedIntWithin(reader, bodyEndBit, out uint bgFlags))
            {
                if (embedded)
                {
                    throw new DwgException("The embedded MTEXT background flags extend past the end of the record body.");
                }
                report?.Invoke("The MTEXT background flags extend past the end of the record body and are not reported.");
            }
            else
            {
                bool storesFields = (bgFlags & 0x01) != 0 || (year >= 2018 && (bgFlags & 0x10) != 0);
                if (storesFields)
                {
                    background = ReadMTextBackgroundFields(reader, strings, year, bgFlags, bodyEndBit, report, embedded);
                }
                else if ((bgFlags & 0x02) != 0)
                {
                    background = new DwgMTextBackground(bgFlags, double.NaN, null, null, null, null);
                }
            }
        }

        double rotation = Math.Atan2(xAxisY, xAxisX);
        return (DwgEntityKind.MText, [x, y, z, textHeight, rotation, rectWidth, attachment], text);
    }

    /// <summary>
    /// Reads the optional scale, colour and names of an MTEXT background. Standalone MTEXT can keep the text
    /// after a damaged fill tail; an embedded tail must be readable before the attribute fields can be located.
    /// </summary>
    private static DwgMTextBackground? ReadMTextBackgroundFields(BitReaderMsb reader, RecordStringStream strings,
        int year, uint flags, int bodyEndBit, Action<string>? report, bool embedded)
    {
        try
        {
            double scale = reader.ReadPackedDouble();
            ushort colorIndex = (ushort)reader.ReadPackedShort();
            uint packedColor = reader.ReadPackedInt();
            EnsureWithinBody(reader, bodyEndBit, "MTEXT background color");
            byte colorNames = reader.ReadRawByte();
            EnsureWithinBody(reader, bodyEndBit, "MTEXT background color names");
            // A book follows its name, so it cannot be located once the name fails.
            string? colorName = null;
            string? colorBook = null;
            bool namesIntact = true;
            if ((colorNames & 1) != 0)
            {
                namesIntact = TryReadMTextName(strings, reader, year, "MTEXT background colour name", report, embedded, out colorName);
            }

            if (namesIntact && (colorNames & 2) != 0)
            {
                namesIntact = TryReadMTextName(strings, reader, year, "MTEXT background colour book", report, embedded, out colorBook);
            }

            // Before R2007 the names are inline, ahead of the transparency: a failed one leaves the cursor at its
            // length, so the transparency cannot be located. A separate string stream does not move it.
            uint? transparency = null;
            if (namesIntact || year >= 2007)
            {
                transparency = reader.ReadPackedInt();
                EnsureWithinBody(reader, bodyEndBit, "MTEXT background transparency");
                // The R2004 tail ends at the handle stream. An oversized inline name can consume
                // part of the transparency and still leave a valid packed integer before that boundary.
                if (year < 2007 && reader.PositionBit != bodyEndBit)
                {
                    report?.Invoke("The MTEXT background tail ends before the record body boundary; " +
                        "its colour names and transparency are not reported.");
                    colorName = colorBook = null;
                    transparency = null;
                }
            }

            return new DwgMTextBackground(flags, scale, new(colorIndex, packedColor, colorNames),
                colorName, colorBook, transparency);
        }
        catch (DwgException ex) when (!embedded)
        {
            report?.Invoke($"The MTEXT background fill was not read completely and is not reported: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Reads a packed integer only when its tag and payload end within the record body, so no bit is borrowed from
    /// the string stream. The cursor is left at the start of the integer when it does not fit.
    /// </summary>
    private static bool TryReadPackedIntWithin(BitReaderMsb reader, int bodyEndBit, out uint value)
    {
        value = 0;
        int start = reader.PositionBit;
        if (start + 2 > bodyEndBit)
        {
            return false;
        }

        uint tag = reader.ReadTwoBits();
        reader.SeekBit(start);
        int payloadBits = tag switch
        {
            0 => 32,
            1 => 8,
            _ => 0,
        };
        if (start + 2 + payloadBits > bodyEndBit)
        {
            return false;
        }

        value = reader.ReadPackedInt();
        return true;
    }

    /// <summary>
    /// Reads one announced MTEXT colour name or book. An incomplete standalone name is reported and returns
    /// false; an embedded one throws because the tag follows it in the same string stream.
    /// </summary>
    private static bool TryReadMTextName(RecordStringStream strings, BitReaderMsb reader, int year, string what,
        Action<string>? report, bool embedded, out string? value)
    {
        try
        {
            value = strings.ReadAnnounced(reader, what, year);
            return true;
        }
        catch (DwgException ex) when (!embedded)
        {
            report?.Invoke($"The {what} was not read completely and is not reported: {ex.Message}");
            value = null;
            return false;
        }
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

        (_, _, string text) = DecodeMText(reader, strings, year, out _, out _, out _, out _, embedded: true);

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

    private static bool IsLegacyFixedPrimitive(ushort typeCode) =>
        LegacyPrimitiveDoubleCount(typeCode) != 0 || typeCode is 0x07 or 0x08 or 0x0F or 0x1C or 0x1F or 0x20;

    // R13/R14 circular, line and point fields consist entirely of explicitly packed doubles.
    private static int LegacyPrimitiveDoubleCount(ushort typeCode) => typeCode switch
    {
        0x11 or 0x13 => 10, // ARC or LINE
        0x12 or 0x1B => 8,  // CIRCLE or POINT
        _ => 0
    };

    private static double ReadThickness(BitReaderMsb reader, int year = 2000) =>
        year >= 2000 && reader.ReadBit() ? 0.0 : reader.ReadPackedDouble();

    private static double[] ReadExtrusion(BitReaderMsb reader, int year = 2000)
    {
        if (year >= 2000 && reader.ReadBit())
        {
            return [0.0, 0.0, 1.0];
        }

        return [reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble()];
    }

    private static (DwgEntityKind, double[]) DecodeLine(BitReaderMsb reader, int year,
        out DwgPoint3D? extrusion, out double thickness)
    {
        if (year < 2000)
        {
            // R13 and R14 store two packed 3D points followed by explicit
            // packed thickness and normal, with no default-value flag bits.
            var points = new double[6];
            for (int i = 0; i < points.Length; i++) points[i] = reader.ReadPackedDouble();
            thickness = reader.ReadPackedDouble();
            var n = new DwgPoint3D(reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble());
            extrusion = n.X == 0 && n.Y == 0 && n.Z == 1 ? null : n;
            return (DwgEntityKind.Line, points);
        }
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

    private static (DwgEntityKind, double[]) DecodeCircle(BitReaderMsb reader, int year, out DwgPoint3D? extrusion,
        out double thickness)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double radius = reader.ReadPackedDouble();
        thickness = ReadThickness(reader, year);
        var normal = ReadExtrusion(reader, year);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        return (DwgEntityKind.Circle, [cx, cy, cz, radius]);
    }

    private static (DwgEntityKind, double[]) DecodeArc(BitReaderMsb reader, int year, out DwgPoint3D? extrusion,
        out double thickness)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double radius = reader.ReadPackedDouble();
        thickness = ReadThickness(reader, year);
        var normal = ReadExtrusion(reader, year);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        double startAngle = reader.ReadPackedDouble();
        double endAngle = reader.ReadPackedDouble();
        return (DwgEntityKind.Arc, [cx, cy, cz, radius, startAngle, endAngle]);
    }

    private static (DwgEntityKind, double[]) DecodePoint(BitReaderMsb reader, int year,
        out DwgPoint3D? extrusion, out double thickness, out double rotation)
    {
        double x = reader.ReadPackedDouble();
        double y = reader.ReadPackedDouble();
        double z = reader.ReadPackedDouble();
        thickness = ReadThickness(reader, year);
        var normal = ReadExtrusion(reader, year);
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

    private static (DwgEntityKind, double[]) DecodeSolidOrTrace(BitReaderMsb reader, int year, out DwgPoint3D? extrusion, out double thickness)
    {
        thickness = ReadThickness(reader, year);
        double elevation = reader.ReadPackedDouble();
        double x1 = reader.ReadRawDouble();
        double y1 = reader.ReadRawDouble();
        double x2 = reader.ReadRawDouble();
        double y2 = reader.ReadRawDouble();
        double x3 = reader.ReadRawDouble();
        double y3 = reader.ReadRawDouble();
        double x4 = reader.ReadRawDouble();
        double y4 = reader.ReadRawDouble();
        var normal = ReadExtrusion(reader, year);
        extrusion = normal[0] == 0 && normal[1] == 0 && normal[2] == 1
            ? null : new DwgPoint3D(normal[0], normal[1], normal[2]);
        return (DwgEntityKind.Solid, [x1, y1, elevation, x2, y2, elevation, x3, y3, elevation, x4, y4, elevation]);
    }

    private static (DwgEntityKind, double[]) DecodeFace3d(BitReaderMsb reader, int year, out byte invisibleEdges)
    {
        if (year < 2000)
        {
            var corners = new double[12];
            for (int i = 0; i < corners.Length; i++) corners[i] = reader.ReadPackedDouble();
            // All four bits are defined. A larger value can indicate that a shortened body
            // has consumed part of the common reference stream as its edge mask.
            uint flags = reader.ReadPackedShort();
            if (flags > 0x0F)
                throw new DwgException("Invalid legacy 3DFACE invisible edge mask.");
            invisibleEdges = (byte)flags;
            return (DwgEntityKind.Face3d, corners);
        }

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

        double sx = 1.0, sy = 1.0, sz = 1.0;
        if (year < 2000)
        {
            sx = reader.ReadPackedDouble();
            sy = reader.ReadPackedDouble();
            sz = reader.ReadPackedDouble();
        }
        else
        {
            uint scaleFlag = reader.ReadTwoBits();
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
}
