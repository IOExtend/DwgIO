using System.Buffers;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using DwgIO.Internal.Parsing;
using DwgIO.Model;

namespace DwgIO.Dxf;

/// <summary>Writes decoded drawings to ASCII DXF (UTF-8, AC1021): the whole drawing with <see cref="WriteDrawing(DwgDocument, Stream)"/>, or only
/// supported model-space geometry with <see cref="Write"/>.</summary>
public static partial class DwgDxfExporter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const string ModelRecord = "1B";
    private const ulong ModelRecordHandle = 0x1B;
    private const string PaperRecord = "1C";
    private const string LayerTable = "10";
    // Fixed table, block and object handles sit below the generated layer and entity range.
    private const string NormalPlotStyle = "27";
    private const ulong FirstLayerHandle = 0x100;
    private const int TextGroupByteLimit = 2049;
    private const double EllipseParameterTolerance = 1e-8;
    private const double OcsAxisCutoff = 1.0 / 64.0;
    private const double OcsAxisNudge = 1e-14;
    // The relative distance from the cutoff that a direction kept as is must have. Readers'
    // normalization roundings differ by a few units in the last place (about 1e-15 relative).
    private const double OcsAxisHeadroom = 1e-14;
    // The largest coordinate a world or OCS point may reach, leaving room for rounding differences between readers.
    private const double WorldLimit = double.MaxValue * (1 - 1e-12);
    // A stabilized extrusion may rotate the OCS basis slightly. Reject a polyline when that
    // moves its vertices more than this fraction of an incident segment's length.
    private const double OcsDisplacementRatio = 1e-9;
    // Circular geometry has a separate radius and endpoint budget; do not change
    // the polyline vertex tolerance when accepting a negligible basis adjustment.
    private const double CircularDisplacementRatio = 1e-6;

    /// <summary>
    /// Writes LINE, POINT, CIRCLE, ARC, LWPOLYLINE, plain 2D and 3D POLYLINE, nonperiodic clamped SPLINE, ELLIPSE, RAY, XLINE,
    /// 3DFACE, SOLID, TRACE, TEXT and plain MTEXT in drawing units. SPLINE uses the stored control points, knots and weights;
    /// closed curves require coincident endpoint control positions; fit-point and periodic splines are not reconstructed.
    /// Curve-fit and spline-fit 3D polylines are reported as unsupported.
    /// Full-turn arcs are written as circles. Near-full arcs whose DXF angles round to the same
    /// value are written as two arcs; short arcs with coincident DXF angles are counted as invalid.
    /// Near the OCS axis cutoff, SOLID and TRACE corners and CIRCLE and ARC centers may be
    /// re-expressed. Fills without safely representable world corners are counted as invalid.
    /// The output stream remains open. DXF handles are newly assigned; blocks, sheets, custom
    /// linetypes, text styles, colour-book references and unsupported entities are not reconstructed.
    /// </summary>
    public static DwgDxfExportResult Write(DwgDocument document, Stream output)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);

        var layers = new Dictionary<string, DwgLayerInfo>(StringComparer.OrdinalIgnoreCase);
        var layersByHandle = new Dictionary<ulong, string>();
        foreach (var layer in document.Layers)
        {
            if (IsLayerName(layer.Name))
            {
                layers.TryAdd(layer.Name, layer);
                layersByHandle.TryAdd(layer.Handle, layer.Name);
            }
        }

        layers.TryAdd("0", new DwgLayerInfo { Handle = 0, Name = "0" });
        ulong extraVertexHandles = 0;
        // Only verified sequences consume child records in the skip counts. An assembled
        // 3D fallback can still supply vertex properties without consuming those records.
        var consumedPolyline3dChildren = new HashSet<ulong>();
        var consumedPolyline2dChildren = new HashSet<ulong>();
        HashSet<ulong>? fallbackPolyline3dVertices = null;
        foreach (var entity in document.Entities)
        {
            if (IsModelSpace(entity) && IsSupported(entity) && LayerName(entity, layersByHandle) is { } name)
            {
                layers.TryAdd(name, new DwgLayerInfo { Handle = 0, Name = name });
                if (entity.Kind == DwgEntityKind.Polyline3d && entity.Geometry is { Length: >= 7 } vertices)
                {
                    extraVertexHandles += (ulong)((vertices.Length - 1) / 3);
                    if ((entity.Polyline3dChildHandles ?? entity.AssembledChildHandles) is { } children
                        && IsValidGeometry(entity, out _))
                    {
                        if (entity.Polyline3dChildHandles is not null)
                            consumedPolyline3dChildren.UnionWith(children);
                        else
                            (fallbackPolyline3dVertices ??= []).UnionWith(children);
                    }
                }
                else if (entity.TypeCode == 0x0F && entity.Geometry is { Length: >= 8 } vertices2d)
                {
                    extraVertexHandles += (ulong)((vertices2d.Length - 2) / 3);
                    if (entity.Polyline2dChildHandles is { } children && IsValidGeometry(entity, out _)
                        && TryPreparePolylineNormal(entity, out _))
                    {
                        consumedPolyline2dChildren.UnionWith(children);
                    }
                }
            }
        }

        using var writer = new StreamWriter(output, Utf8, bufferSize: 8192, leaveOpen: true) { NewLine = "\r\n" };
        var dxf = new Groups(writer)
        {
            Entities = consumedPolyline2dChildren.Count == 0 && consumedPolyline3dChildren.Count == 0 && fallbackPolyline3dVertices is null
                ? []
                : CurrentRecords.SelectEntities(document.Entities.Where(e => e.Kind == DwgEntityKind.Vertex
                    && (consumedPolyline2dChildren.Contains(e.Handle) || consumedPolyline3dChildren.Contains(e.Handle)
                        || fallbackPolyline3dVertices?.Contains(e.Handle) == true)), document.HandleMap),
        };

        dxf.Section("HEADER");
        dxf.Pair(9, "$ACADVER"); dxf.Pair(1, "AC1021");
        dxf.Pair(9, "$HANDSEED");
        // Reserve two handles per source (split arc/ellipse or POLYLINE + SEQEND), plus polyline vertices.
        dxf.Handle(5, FirstLayerHandle + (ulong)layers.Count + 2UL * (ulong)document.Entities.Count + extraVertexHandles);
        dxf.Pair(9, "$INSUNITS");
        var units = document.HeaderVariables?.InsUnits ?? DwgInsUnits.Unitless;
        // AC1021 predates the four US survey units.
        dxf.Pair(70, units <= DwgInsUnits.Parsecs ? (int)units : 0);
        if (document.HeaderVariables is { } header)
        {
            // INSBASE is an independent WCS insertion anchor; do not shift the exported entities.
            var insBase = header.InsBase;
            if (insBase != default && double.IsFinite(insBase.X) && double.IsFinite(insBase.Y) && double.IsFinite(insBase.Z))
            {
                dxf.Pair(9, "$INSBASE");
                dxf.Pair(10, insBase.X);
                dxf.Pair(20, insBase.Y);
                dxf.Pair(30, insBase.Z);
            }

            WriteModelWorkPlane(dxf, header.Variables);

            // Editing limits are a WCS rectangle, not the extents of the exported geometry.
            // Write the pair atomically; never enable checks against missing or invalid limits.
            var limMin = header.LimMin;
            var limMax = header.LimMax;
            double limitWidth = limMax.X - limMin.X, limitHeight = limMax.Y - limMin.Y;
            if (double.IsFinite(limitWidth) && limitWidth > 0 && double.IsFinite(limitHeight) && limitHeight > 0)
            {
                dxf.Pair(9, "$LIMMIN"); dxf.Pair(10, limMin.X); dxf.Pair(20, limMin.Y);
                dxf.Pair(9, "$LIMMAX"); dxf.Pair(10, limMax.X); dxf.Pair(20, limMax.Y);
                dxf.Pair(9, "$LIMCHECK"); dxf.Pair(70, header.LimCheck ? 1 : 0);
            }

            // These slots hold application data, not drawing lengths. Keep their original
            // indices and values even when a slot is zero or its neighbors are absent.
            for (int i = 1; i <= 5; i++)
            {
                string integerName = FormattableString.Invariant($"$USERI{i}");
                if (header.Variables.GetValueOrDefault(integerName) is short integer)
                {
                    dxf.Pair(9, integerName); dxf.Pair(70, integer);
                }
                string realName = FormattableString.Invariant($"$USERR{i}");
                if (header.Variables.GetValueOrDefault(realName) is double real && double.IsFinite(real))
                {
                    dxf.Pair(9, realName); dxf.Pair(40, real);
                }
            }

            // Preserve editing settings, not a request to refit the exported geometry.
            if (header.Variables.GetValueOrDefault("$SPLFRAME") is bool frame)
            {
                dxf.Pair(9, "$SPLFRAME"); dxf.Pair(70, frame ? 1 : 0);
            }
            foreach (string name in new[] { "$SPLINETYPE", "$SPLINESEGS", "$SURFTYPE", "$SURFU", "$SURFV", "$SURFTAB1", "$SURFTAB2" })
            {
                // Skip a slot whose value is outside the setting's domain rather than writing it verbatim.
                if (header.Variables.GetValueOrDefault(name) is short value && IsValidEditingSetting(name, value))
                {
                    dxf.Pair(9, name); dxf.Pair(70, value);
                }
            }

            // Display formats and precision are independent of stored drawing coordinates and INSUNITS.
            if (header.LUnits is >= 1 and <= 5)
            {
                dxf.Pair(9, "$LUNITS"); dxf.Pair(70, header.LUnits);
            }
            if (header.LUprec is >= 0 and <= 8)
            {
                dxf.Pair(9, "$LUPREC"); dxf.Pair(70, header.LUprec);
            }
            if (header.AUnits is >= 0 and <= 4)
            {
                dxf.Pair(9, "$AUNITS"); dxf.Pair(70, header.AUnits);
            }
            if (header.AUprec is >= 0 and <= 8)
            {
                dxf.Pair(9, "$AUPREC"); dxf.Pair(70, header.AUprec);
            }

            // Editing settings are independent of existing angles, text and polyline entity flags.
            if (header.Variables.GetValueOrDefault("$ANGBASE") is double radians)
            {
                double degrees = radians * (180 / Math.PI);
                if (double.IsFinite(degrees))
                {
                    dxf.Pair(9, "$ANGBASE"); dxf.Pair(50, degrees);
                }
            }

            // Explicit false values are necessary because DXF readers may use different defaults.
            dxf.Pair(9, "$ANGDIR"); dxf.Pair(70, header.AngDir ? 1 : 0);
            dxf.Pair(9, "$MIRRTEXT"); dxf.Pair(70, header.MirrText ? 1 : 0);
            dxf.Pair(9, "$PLINEGEN"); dxf.Pair(70, header.PlineGen ? 1 : 0);

            // Header flags only: neither existing geometry nor the preview renderer is changed.
            dxf.Pair(9, "$ORTHOMODE"); dxf.Pair(70, header.OrthoMode ? 1 : 0);
            dxf.Pair(9, "$FILLMODE"); dxf.Pair(70, header.FillMode ? 1 : 0);
            dxf.Pair(9, "$QTEXTMODE"); dxf.Pair(70, header.QTextMode ? 1 : 0);
            dxf.Pair(9, "$PSLTSCALE"); dxf.Pair(70, header.PsLtScale ? 1 : 0);

            // CLAYER references the exported table name, not the source handle. A frozen
            // layer cannot be current, and a discarded duplicate must not select another layer.
            ulong currentHandle = header.Handles.CurrentLayer;
            if (currentHandle != 0 && layersByHandle.TryGetValue(currentHandle, out string? currentName)
                && layers.TryGetValue(currentName, out var currentLayer) && currentLayer.Handle == currentHandle
                && !currentLayer.IsFrozen && currentLayer.Name != "0")
            {
                dxf.Pair(9, "$CLAYER"); dxf.Pair(8, currentLayer.Name);
            }

            if (header.Measurement is 0 or 1)
            {
                dxf.Pair(9, "$MEASUREMENT"); dxf.Pair(70, header.Measurement.Value);
            }

            dxf.Pair(9, "$PDMODE"); dxf.Pair(70, header.PdMode);
            if (double.IsFinite(header.PdSize))
            {
                dxf.Pair(9, "$PDSIZE"); dxf.Pair(40, header.PdSize);
            }

            // Group 62 cannot represent true colour, and an unrecognized colour method leaves an index the file does
            // not store. Only a decoded index or BYBLOCK/BYLAYER setting is written as the current colour.
            if (CanWriteCurrentColor(header))
            {
                dxf.Pair(9, "$CECOLOR"); dxf.Pair(62, header.CeColorIndex);
            }

            // DXF uses hundredths of a millimetre or a sentinel, not the packed DWG lineweight index. A reserved
            // packed code is not the DEFAULT it falls back to, so the variable is left out and BYLAYER applies.
            if (CanWriteCurrentLineWeight(header))
            {
                dxf.Pair(9, "$CELWEIGHT"); dxf.Pair(370, header.CeLWeight);
            }

            // These flags share a DWG word with CELWEIGHT but remain valid even if its index is reserved.
            if (header.Variables.GetValueOrDefault("$ENDCAPS") is short caps and >= 0 and <= 3)
            {
                dxf.Pair(9, "$ENDCAPS"); dxf.Pair(280, caps);
            }

            if (header.Variables.GetValueOrDefault("$JOINSTYLE") is short join and >= 0 and <= 3)
            {
                dxf.Pair(9, "$JOINSTYLE"); dxf.Pair(280, join);
            }

            if (header.Variables.GetValueOrDefault("$LWDISPLAY") is bool display)
            {
                dxf.Pair(9, "$LWDISPLAY"); dxf.Pair(290, display ? 1 : 0);
            }

            // Editing defaults do not replace the scales or heights already stored on entities.
            if (header.LtScale > 0 && double.IsFinite(header.LtScale))
            {
                dxf.Pair(9, "$LTSCALE"); dxf.Pair(40, header.LtScale);
            }

            if (header.CeLtScale > 0 && double.IsFinite(header.CeLtScale))
            {
                dxf.Pair(9, "$CELTSCALE"); dxf.Pair(40, header.CeLtScale);
            }

            if (header.TextSize > 0 && double.IsFinite(header.TextSize))
            {
                dxf.Pair(9, "$TEXTSIZE"); dxf.Pair(40, header.TextSize);
            }

            // Editing lengths are independent of existing geometry. Zero fillet/chamfer
            // distances are meaningful; do not omit them or invent values when unavailable.
            if (header.TraceWid is double traceWid && traceWid > 0 && double.IsFinite(traceWid))
            {
                dxf.Pair(9, "$TRACEWID"); dxf.Pair(40, traceWid);
            }
            if (header.SketchInc is double sketchInc && sketchInc > 0 && double.IsFinite(sketchInc))
            {
                dxf.Pair(9, "$SKETCHINC"); dxf.Pair(40, sketchInc);
            }
            if (header.FilletRad is double filletRad && filletRad >= 0 && double.IsFinite(filletRad))
            {
                dxf.Pair(9, "$FILLETRAD"); dxf.Pair(40, filletRad);
            }
            if (header.ChamferA is double chamferA && chamferA >= 0 && double.IsFinite(chamferA))
            {
                dxf.Pair(9, "$CHAMFERA"); dxf.Pair(40, chamferA);
            }
            if (header.ChamferB is double chamferB && chamferB >= 0 && double.IsFinite(chamferB))
            {
                dxf.Pair(9, "$CHAMFERB"); dxf.Pair(40, chamferB);
            }
            if (header.ChamferC is double chamferC && chamferC >= 0 && double.IsFinite(chamferC))
            {
                dxf.Pair(9, "$CHAMFERC"); dxf.Pair(40, chamferC);
            }

            // These are defaults for future entities, not replacements for entity widths or thickness.
            if (header.Thickness != 0 && double.IsFinite(header.Thickness))
            {
                dxf.Pair(9, "$THICKNESS"); dxf.Pair(40, header.Thickness);
            }

            if (header.PlineWid > 0 && double.IsFinite(header.PlineWid))
            {
                dxf.Pair(9, "$PLINEWID"); dxf.Pair(40, header.PlineWid);
            }

            // Only built-in linetypes exist in the exported table. An unknown or ambiguous
            // handle must not silently select an unrelated linetype.
            var handles = header.Handles;
            ulong current = handles.CurrentLinetype;
            if (current != 0)
            {
                string? name = (current == handles.ByLayerLinetype, current == handles.ByBlockLinetype,
                    current == handles.ContinuousLinetype) switch
                {
                    (true, false, false) => "BYLAYER",
                    (false, true, false) => "BYBLOCK",
                    (false, false, true) => "CONTINUOUS",
                    _ => null,
                };
                if (name is not null)
                {
                    dxf.Pair(9, "$CELTYPE"); dxf.Pair(6, name);
                }
            }
        }

        dxf.EndSection();
        dxf.Section("TABLES");
        WriteTables(dxf, layers.Values);
        dxf.EndSection();

        dxf.Section("BLOCKS");
        WriteSpaceBlock(dxf, ModelRecord, "*Model_Space", "1D", "1E");
        WriteSpaceBlock(dxf, PaperRecord, "*Paper_Space", "1F", "20");
        dxf.EndSection();

        int written = 0;
        int outsideModelSpace = 0;
        int invalid = 0;
        var skipped = new SortedDictionary<DwgEntityKind, int>();
        dxf.NextHandle = FirstLayerHandle + (ulong)layers.Count;
        dxf.Section("ENTITIES");
        foreach (var entity in document.Entities)
        {
            if ((entity.TypeCode is (0x0B or 0x06) && consumedPolyline3dChildren.Contains(entity.Handle))
                || (entity.TypeCode is (0x0A or 0x06) && consumedPolyline2dChildren.Contains(entity.Handle)))
            {
                continue;
            }

            if (!IsModelSpace(entity))
            {
                outsideModelSpace++;
            }
            else if (!IsSupported(entity))
            {
                skipped[entity.Kind] = skipped.GetValueOrDefault(entity.Kind) + 1;
            }
            else if (LayerName(entity, layersByHandle) is not { } layer)
            {
                invalid++;
            }
            else if (IsUnsupportedMText(entity))
            {
                skipped[entity.Kind] = skipped.GetValueOrDefault(entity.Kind) + 1;
            }
            else if (!IsValidGeometry(entity, out string? encodedText))
            {
                invalid++;
            }
            else
            {
                int count = WriteEntity(dxf, entity, layers[layer].Name, encodedText);
                written += count;
                if (count == 0)
                {
                    invalid++;
                }
            }
        }

        dxf.EndSection();
        WritePrimitiveObjects(dxf);
        dxf.Pair(0, "EOF");
        return new DwgDxfExportResult(written, outsideModelSpace, invalid,
            new ReadOnlyDictionary<DwgEntityKind, int>(skipped));

        // A verified R13/R14 model-block member need not carry the direct model-space mode.
        bool IsModelSpace(DwgEntity entity) =>
            entity.IsModelSpace || (document.Version.Year < 2000 && entity.Space == DwgSpace.Model);
    }

    // Domains of the spline and smooth settings: SURFTYPE codes are 5, 6 and 8 (the unsmoothed
    // POLYLINE group 75 code 0 is not a drawing-wide PEDIT mode), SPLINETYPE is 5 or 6, densities
    // are 0-200, mesh tabulation counts are 2-32766, and a spline segment count of zero is not
    // meaningful.
    private static bool IsValidEditingSetting(string name, short value) => name switch
    {
        "$SPLINETYPE" => value is 5 or 6,
        "$SPLINESEGS" => value != 0,
        "$SURFTYPE" => value is 5 or 6 or 8,
        "$SURFU" or "$SURFV" => value is >= 0 and <= 200,
        "$SURFTAB1" or "$SURFTAB2" => value is >= 2 and <= 32766,
        _ => true,
    };

    private static bool IsLayerName(string name)
    {
        if (name.Length is 0 or > 255 || string.IsNullOrWhiteSpace(name) || !name.AsSpan().Trim().SequenceEqual(name))
        {
            return false;
        }

        foreach (var rune in name.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || rune.Value == Rune.ReplacementChar.Value
                || (rune.IsAscii && "<>/\\\":;?*|=`".Contains((char)rune.Value, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return true;
    }

    private static string? LayerName(DwgEntity entity, Dictionary<ulong, string> layersByHandle)
    {
        // An unread layer reference is not the default layer: the entity has no layer to be written on.
        if (entity.LayerUnread)
        {
            return null;
        }

        if (entity.LayerName is { } explicitName)
        {
            return IsLayerName(explicitName) ? explicitName : null;
        }

        return entity.LayerHandle is ulong handle && handle != 0 ? layersByHandle.GetValueOrDefault(handle) : "0";
    }

    private static bool IsSupported(DwgEntity entity) =>
        entity.Kind is DwgEntityKind.Line or DwgEntityKind.Point or DwgEntityKind.Circle or DwgEntityKind.Arc or DwgEntityKind.Ellipse
            or DwgEntityKind.Ray or DwgEntityKind.XLine or DwgEntityKind.Face3d
        || entity is { Kind: DwgEntityKind.Spline, TypeCode: 0x24, Spline: { IsPeriodic: false, ControlTolerance: not null } }
        || entity is { Kind: DwgEntityKind.Text, TypeCode: 0x01 }
        || entity is { Kind: DwgEntityKind.MText, TypeCode: 0x2C }
        || entity is { Kind: DwgEntityKind.Solid, TypeCode: 0x1F or 0x20 }
        || entity is { Kind: DwgEntityKind.Polyline3d, TypeCode: 0x10, IsPolyline3dFitted: false }
        || entity is { Kind: DwgEntityKind.Polyline, TypeCode: 0x4D }
        || (entity is { Kind: DwgEntityKind.Polyline, TypeCode: 0x0F, Polyline2dCurveType: 0 }
            && entity.Polyline2dChildHandles is not null && entity.Polyline2dFlags is uint flags
            && entity.Polyline2dVertexFlags is { } roles && (flags & ~129u) == 0 && roles.All(f => f == 0));

    private static bool IsValidGeometry(DwgEntity entity, out string? encodedText)
    {
        encodedText = null;
        if (entity.Kind == DwgEntityKind.Spline)
            return entity.Spline is { } spline && IsValidSpline(spline);

        int required = entity.Kind switch
        {
            DwgEntityKind.Line or DwgEntityKind.Arc or DwgEntityKind.Ray or DwgEntityKind.XLine => 6,
            DwgEntityKind.Circle => 4,
            DwgEntityKind.Text => 9,
            DwgEntityKind.MText => 7,
            DwgEntityKind.Ellipse or DwgEntityKind.Face3d or DwgEntityKind.Solid => 12,
            DwgEntityKind.Polyline3d => 7, // Closed flag and at least two XYZ vertices.
            DwgEntityKind.Polyline => 8, // Closed flag, elevation and at least two vertex triples.
            _ => 3,
        };
        if (entity.Geometry is not { } geometry || geometry.Length < required)
        {
            return false;
        }

        if (entity.Kind == DwgEntityKind.Polyline)
        {
            if ((geometry.Length - 2) % 3 != 0 || geometry[0] is not (0 or 1)
                || !IsUsableNormal(entity.PolylineExtrusion))
            {
                return false;
            }

            if (entity.LwPolylineAppearance is { } appearance &&
                (!double.IsFinite(appearance.Thickness) || !double.IsFinite(appearance.ConstantWidth) ||
                 appearance.ConstantWidth < 0 || (appearance.VertexWidths is { } widths &&
                    (widths.Length != (geometry.Length - 2) / 3 ||
                     widths.Any(w => !double.IsFinite(w.X) || !double.IsFinite(w.Y) || w.X < 0 || w.Y < 0)))))
            {
                return false;
            }

            if (entity.TypeCode == 0x0F)
            {
                int count = (geometry.Length - 2) / 3;
                if (!double.IsFinite(entity.PolylineThickness)
                    || entity.Polyline2dChildHandles?.Length != count + 1
                    || entity.Polyline2dVertexFlags?.Count != count
                    || (entity.Polyline2dFlags.GetValueOrDefault() & 1u) != (uint)geometry[0]
                    || (entity.PolylineDefaultWidths is { } defaults && !IsValidWidthPair(defaults))
                    || (entity.PolylineVertexWidths is { } legacyWidths
                        && (legacyWidths.Count != count || legacyWidths.Any(w => !IsValidWidthPair(w)))))
                    return false;
            }

            required = geometry.Length;
        }

        if (entity.Kind == DwgEntityKind.Polyline3d)
        {
            if ((geometry.Length - 1) % 3 != 0 || geometry[0] is not (0 or 1))
            {
                return false;
            }

            required = geometry.Length;
        }

        for (int i = 0; i < required; i++)
        {
            if (!double.IsFinite(geometry[i]))
            {
                return false;
            }
        }

        if (entity.Kind is DwgEntityKind.Ray or DwgEntityKind.XLine)
        {
            return MaxComponent(geometry[3], geometry[4], geometry[5]) > 0;
        }

        if (entity.Kind == DwgEntityKind.Text)
        {
            return IsValidText(entity, geometry, out encodedText);
        }

        if (entity.Kind == DwgEntityKind.MText)
        {
            return IsValidMText(entity, geometry, out encodedText);
        }

        if (entity.Kind == DwgEntityKind.Solid)
        {
            return double.IsFinite(entity.SolidThickness) && IsUsableNormal(entity.SolidExtrusion);
        }

        if (entity.Kind == DwgEntityKind.Ellipse)
        {
            return IsValidEllipse(geometry);
        }

        return entity.Kind is not (DwgEntityKind.Circle or DwgEntityKind.Arc)
            || (geometry[3] > 0 && IsUsableNormal(entity.CircularExtrusion));
    }

    private static bool IsValidWidthPair(DwgPoint2D pair) =>
        double.IsFinite(pair.X) && double.IsFinite(pair.Y) && pair.X >= 0 && pair.Y >= 0;

    private static bool IsValidSpline(DwgSplineData spline)
    {
        int degree = spline.Degree, count = spline.ControlPoints.Count;
        var knots = spline.Knots;
        // The DXF count fields are signed 16-bit values. Keep the native curve, not a sampled approximation.
        if (count == 0 || degree < 1 || degree >= count || count > short.MaxValue || knots.Count > short.MaxValue
            || knots.Count != count + degree + 1
            || spline.KnotTolerance is not { } knotTolerance || !double.IsFinite(knotTolerance) || knotTolerance < 0
            || spline.ControlTolerance is not { } controlTolerance || !double.IsFinite(controlTolerance) || controlTolerance < 0
            || !(knots[degree] < knots[count]))
            return false;

        int multiplicity = 0;
        for (int i = 0; i < knots.Count; i++)
        {
            if (!double.IsFinite(knots[i]) || (i > 0 && knots[i] < knots[i - 1])) return false;
            multiplicity = i > 0 && knots[i] == knots[i - 1] ? multiplicity + 1 : 1;
            if (multiplicity > degree + 1 || (multiplicity > degree && i >= degree + 1 && i < count))
                return false;
        }

        if (knots[0] != knots[degree] || knots[count] != knots[^1]) return false;
        foreach (var point in spline.ControlPoints)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
                return false;
        }

        if (spline.Weights is { } weights
            && (weights.Count != count || weights.Any(weight => !double.IsFinite(weight) || weight <= 0)))
            return false;

        // A clamped curve interpolates its first and last control locations. Closing
        // different endpoints would change the native curve, so do not repair it.
        return !spline.IsClosed || spline.ControlPoints[0] == spline.ControlPoints[count - 1];
    }

    private static bool IsValidMText(DwgEntity entity, double[] geometry, out string? encodedText)
    {
        encodedText = null;
        if (!TryReadValidMText(entity, geometry, out var layout, out string text)
            || !IsSupportedMTextContent(layout, text))
        {
            return false;
        }

        encodedText = text;
        return true;
    }

    private static bool IsUnsupportedMText(DwgEntity entity) =>
        entity is { Kind: DwgEntityKind.MText, Geometry: { } geometry }
        && TryReadValidMText(entity, geometry, out var layout, out string text)
        && !IsSupportedMTextContent(layout, text);

    // The output is AC1021: preserve confirmed fill settings, not the later text-frame bit.
    // DXF MTEXT uses group 63 for ACI and 421 for true color, separate from the entity color.
    // Source: AutoCAD DXF MTEXT group codes (90, 45, 63, 420–429).
    private static void WriteMTextBackground(Groups dxf, DwgMTextBackground? background)
    {
        // Bit 16 alone is a text frame, not a fill. Bit 1 is a fill; bit 2 is the drawing-window fill mode.
        if (background is not { Flags: var flags } fill || (flags & 0x03) == 0)
        {
            return;
        }

        bool window = (flags & 2) != 0;
        if (fill.Color is not { } color)
        {
            // A drawing-window fill may be stored without its scale and colour: write the default border.
            if (window)
            {
                dxf.Pair(90, 3);
                dxf.Pair(45, DefaultMTextBorderScale);
                dxf.Pair(63, 7);
            }

            return;
        }

        if (fill.Scale is not (>= 1 and <= 5))
        {
            return;
        }

        uint method = color.PackedColor >> 24;
        uint indexed = color.Rgb;
        bool rgb = method == 0xC2;
        if (!window && !rgb && !(method == 0xC3 && indexed is >= 1 and <= 255))
            return;

        dxf.Pair(90, window ? 3 : 1);
        dxf.Pair(45, fill.Scale);
        // A true-color group overrides the indexed fallback. A window fill ignores its color.
        dxf.Pair(63, method == 0xC3 && indexed is >= 1 and <= 255 ? (int)indexed
            : color.ColorIndex is >= 1 and <= 255 ? (int)color.ColorIndex : 7);
        if (!window && rgb)
            dxf.Pair(421, (int)color.Rgb);

        // Group 441 stores the background value, not entity transparency (440).
        // Preserve all 32 bits and distinguish an explicit zero from an unread tail.
        if (fill.Transparency is uint transparency)
            dxf.Pair(441, unchecked((int)transparency));
    }

    // AutoCAD's default border offset for an MTEXT background fill. Used only when the record stores no scale.
    private const double DefaultMTextBorderScale = 1.5;

    private static bool TryReadValidMText(DwgEntity entity, double[] geometry,
        out DwgMTextLayout layout, out string text)
    {
        layout = default;
        text = null!;
        if (geometry.Length != 7 || geometry[3] <= 0 || geometry[5] < 0
            || geometry[6] is < 1 or > 9 || geometry[6] != (int)geometry[6]
            || entity.MTextLayout is not { } storedLayout
            || !double.IsFinite(storedLayout.LineSpacingFactor)
            || storedLayout.LineSpacingFactor is < 0.25 or > 4 || !IsUsableNormal(entity.MTextExtrusion)
            || entity.Text is not { Length: > 0 } storedText)
        {
            return false;
        }

        layout = storedLayout;
        text = storedText;
        var baseline = MTextBaseline(entity, geometry);
        if (!IsUsableNormal(baseline)) return false;
        var x = RenormalizeDirection(baseline.X, baseline.Y, baseline.Z);
        var sourceNormal = entity.MTextExtrusion ?? new DwgPoint3D(0, 0, 1);
        var n = RenormalizeDirection(sourceNormal.X, sourceNormal.Y, sourceNormal.Z);
        if (Math.Abs(x.X * n.X + x.Y * n.Y + x.Z * n.Z) > 1e-9) return false;

        // Conservatively bound the outline near the WCS anchor, including the paragraph layout.
        double reach = geometry[5] + geometry[3] * (2 + 2 * text.Length * Math.Max(1, layout.LineSpacingFactor));
        return double.IsFinite(reach) && Math.Abs(geometry[0]) + reach <= WorldLimit
            && Math.Abs(geometry[1]) + reach <= WorldLimit && Math.Abs(geometry[2]) + reach <= WorldLimit;
    }

    // Unsupported-content checks: formatting and control tokens and undocumented
    // spacing or direction codes are reported as unsupported, not as invalid geometry.
    private static bool IsSupportedMTextContent(DwgMTextLayout layout, string text)
    {
        if (layout.DrawingDirection is not (1 or 3 or 5) || layout.LineSpacingStyle is not (1 or 2))
        {
            return false;
        }

        // Plain text, literal escapes, paragraph breaks, line decorations and colour changes.
        // Validate before writing any chunks; strike-through was introduced in R2013.
        // Do not reinterpret fields, font/style commands, Unicode escapes or DXF control tokens.
        if (text.Contains("%%", StringComparison.Ordinal) || text.Contains("%<", StringComparison.Ordinal))
            return false;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (remaining[0] == '\\')
            {
                if (remaining.Length < 2) return false;
                if (remaining[1] is 'C' or 'c')
                {
                    // Accept complete indexed (ACI 0–256) or 24-bit RGB commands.
                    // Scan the original ASCII digits and preserve the token verbatim.
                    bool indexed = remaining[1] == 'C';
                    int digitLimit = indexed ? 3 : 8;
                    int maximum = indexed ? 256 : 0xFFFFFF;
                    int end = 2, value = 0;
                    while (end < remaining.Length && end < 2 + digitLimit && remaining[end] is >= '0' and <= '9')
                    {
                        value = value * 10 + remaining[end++] - '0';
                    }
                    if (end == 2 || end >= remaining.Length || remaining[end] != ';' || value > maximum) return false;
                    remaining = remaining[(end + 1)..];
                    continue;
                }
                if (remaining[1] is not ('P' or '\\' or '{' or '}' or '~' or 'L' or 'l' or 'O' or 'o')) return false;
                remaining = remaining[2..];
                continue;
            }

            if (Rune.DecodeFromUtf16(remaining, out var rune, out int consumed) != OperationStatus.Done
                || Rune.IsControl(rune) || rune.Value is '{' or '}' or '^' or 0x2028 or 0x2029) return false;
            remaining = remaining[consumed..];
        }

        return true;
    }

    // DXF MTEXT stores full 250-character chunks in group 3 and the remaining
    // characters (possibly none) in group 1. Count Unicode scalars to keep
    // supplementary characters intact; paragraph tokens are read after concatenation.
    private static void WriteMTextChunks(Groups dxf, string text)
    {
        const int chunkSize = 250;
        int start = 0, end = 0, count = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            end += rune.Utf16SequenceLength;
            if (++count == chunkSize)
            {
                dxf.Pair(3, text.Substring(start, end - start));
                start = end;
                count = 0;
            }
        }

        dxf.Pair(1, text[start..]);
    }

    private static DwgPoint3D MTextBaseline(DwgEntity entity, double[] geometry) =>
        entity.MTextXAxis ?? new DwgPoint3D(Math.Cos(geometry[4]), Math.Sin(geometry[4]), 0);

    private static bool IsValidText(DwgEntity entity, double[] geometry, out string? encodedText)
    {
        encodedText = null;
        return entity.Text is { Length: > 0 } text && entity.TextPlacement is { } placement
            && IsValidTextLine(text, placement, geometry, entity.TextExtrusion, out encodedText);
    }

    /// <summary>Checks the content and placement of a single-line text: a TEXT, or an attribute, whose text can be empty.</summary>
    private static bool IsValidTextLine(string text, DwgTextPlacement placement, double[] geometry, DwgPoint3D? extrusion,
        out string? encodedText, bool decodeEscapes = true)
    {
        encodedText = null;
        if (!double.IsFinite(placement.Thickness) || (placement.GenerationFlags & ~6) != 0
            || geometry[3] <= 0 || geometry[5] <= 0 || Math.Abs(SignedTextSlant(geometry[6])) >= Math.PI / 2)
        {
            return false;
        }

        bool[]? fromEscape = null;
        string decoded = decodeEscapes ? DecodeUnicodeEscapes(text, out fromEscape) : text;
        if (decoded.Length > TextGroupByteLimit || (fromEscape is not null && FormsTokenFromEscape(decoded, fromEscape)))
        {
            return false;
        }

        var remaining = decoded.AsSpan();
        while (!remaining.IsEmpty)
        {
            // Unlike EnumerateRunes, this distinguishes malformed UTF-16 from a literal U+FFFD.
            // A tab is stored as "^I" (see EncodeText); every other control character is refused.
            if (Rune.DecodeFromUtf16(remaining, out var rune, out int consumed) != OperationStatus.Done
                || (Rune.IsControl(rune) && rune.Value != '\t'))
            {
                return false;
            }

            remaining = remaining[consumed..];
        }

        encodedText = EncodeText(decoded);
        if (Utf8.GetByteCount(encodedText) > TextGroupByteLimit)
        {
            return false;
        }

        double h = geometry[7], v = geometry[8];
        if (h is < 0 or > 5 || v is < 0 or > 3 || h != (int)h || v != (int)v || (h >= 3 && v != 0))
        {
            return false;
        }

        var normal = (X: 0.0, Y: 0.0, Z: 1.0);
        if (extrusion is { } stored)
        {
            if (!IsUsableNormal(stored))
            {
                return false;
            }

            normal = RenormalizeDirection(stored.X, stored.Y, stored.Z);
            // Reject cutoff-ambiguous directions instead of rotating anchors or the baseline.
            if (!HasStableOcsAxis(normal.X, normal.Y, normal.Z, UsesWorldYAxis(normal.X, normal.Y)))
            {
                return false;
            }

            normal = RenormalizeDirection(normal.X, normal.Y, normal.Z);
        }

        var xAxis = OcsXAxis(normal.X, normal.Y, normal.Z);
        var yAxis = OcsYAxis(normal, xAxis);
        double height = geometry[3], widthFactor = geometry[5];
        double lean = Math.Abs(Math.Tan(SignedTextSlant(geometry[6])));
        // Allow two text heights per glyph advance and two for its rise or fall. A reader may
        // lay out the stored size before fitting, so bound the stored outline as well.
        double reach = height * (widthFactor * (2 * decoded.Length + 2 * lean) + 2);
        if (h == 0 && v == 0)
        {
            return SafeAnchor(placement.Insert);
        }

        if (placement.Alignment is not { } align)
        {
            return false;
        }

        if (h is 3 or 5 && decoded.Length > 0) // an empty text has no outline to fit
        {
            if (!TryGetLongestTextSpan(placement.Insert, align, xAxis, yAxis, normal, out double span))
            {
                return false;
            }

            // The reader measures the advance in its own Standard font. Allow headroom for a narrow
            // glyph and for readers that fit with or without the stored width factor in the advance.
            double narrowAdvance = height * Math.Min(widthFactor, 1) / 64;
            double stretch = span / narrowAdvance;
            // A scale that rounded to zero collapses the fitted outline. The narrowest advance
            // gives the largest scale; the widest one gives the smallest, divided term by term
            // so an overflowing upper bound cannot report a zero scale.
            double wideStretch = span / height / Math.Max(widthFactor, 1) / (2 * decoded.Length);
            if (stretch <= 0 || !double.IsFinite(stretch) || wideStretch <= 0)
            {
                return false;
            }

            // FIT changes the advance but keeps the height; ALIGNED scales both. The slant can
            // shift the tall edge by its full height times tan(slant), even for narrow text.
            double fittedHeight = h == 3 ? height * stretch : height;
            double fittedReach = span + fittedHeight * (2 + 2 * lean);
            reach = Math.Max(reach, fittedReach);
        }

        return SafeAnchor(placement.Insert) && SafeAnchor(align);

        bool SafeAnchor(DwgPoint3D point) =>
            SafePoint(point) && SafePoint(new DwgPoint3D(point.X, point.Y, point.Z + placement.Thickness));

        bool SafePoint(DwgPoint3D point)
        {
            // The outline extends up to the reach from the point, in the OCS plane and, rotated, in the world.
            double scale = MaxComponent(point.X, point.Y, point.Z);
            return double.IsFinite(scale) && Math.Abs(point.X) + reach <= WorldLimit && Math.Abs(point.Y) + reach <= WorldLimit
                && ((scale <= double.MaxValue / 4 && reach <= double.MaxValue / 8)
                    || (HasSafeWorldComponent(point.X * xAxis.X, point.Y * yAxis.X, point.Z * normal.X, reach)
                        && HasSafeWorldComponent(point.X * xAxis.Y, point.Y * yAxis.Y, point.Z * normal.Y, reach)
                        && HasSafeWorldComponent(point.X * xAxis.Z, point.Y * yAxis.Z, point.Z * normal.Z, reach)));
        }
    }

    // ALIGNED and FIT text is stretched along the span between its two anchors, so a reader needs a
    // span whose length it can measure. Check it in the plane and in space, first as stored and then
    // between the world points a reader derives from the anchors: rounding there can merge two anchors
    // that differ in the OCS. A reader may sum the three terms of a world coordinate in any order.
    private static bool TryGetLongestTextSpan(DwgPoint3D from, DwgPoint3D to, (double X, double Y, double Z) xAxis,
        (double X, double Y, double Z) yAxis, (double X, double Y, double Z) normal, out double span)
    {
        span = 0;
        double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
        double planarSquared = dx * dx + dy * dy, longestSquared = planarSquared + dz * dz;
        if (!HasMeasurableLength(planarSquared) || !HasMeasurableLength(longestSquared))
        {
            return false;
        }

        for (int order = 0; order < 3; order++)
        {
            double wx = WorldComponent(to, xAxis.X, yAxis.X, normal.X, order) - WorldComponent(from, xAxis.X, yAxis.X, normal.X, order);
            double wy = WorldComponent(to, xAxis.Y, yAxis.Y, normal.Y, order) - WorldComponent(from, xAxis.Y, yAxis.Y, normal.Y, order);
            double wz = WorldComponent(to, xAxis.Z, yAxis.Z, normal.Z, order) - WorldComponent(from, xAxis.Z, yAxis.Z, normal.Z, order);
            double u = wx * xAxis.X + wy * xAxis.Y + wz * xAxis.Z;
            double v = wx * yAxis.X + wy * yAxis.Y + wz * yAxis.Z;
            planarSquared = u * u + v * v;
            double spatialSquared = wx * wx + wy * wy + wz * wz;
            if (!HasMeasurableLength(planarSquared) || !HasMeasurableLength(spatialSquared))
            {
                return false;
            }

            longestSquared = Math.Max(longestSquared, Math.Max(planarSquared, spatialSquared));
        }

        span = Math.Sqrt(longestSquared);
        return true;
    }

    private static double WorldComponent(DwgPoint3D point, double xAxis, double yAxis, double normal, int order)
    {
        double a = point.X * xAxis, b = point.Y * yAxis, c = point.Z * normal;
        return order switch { 0 => (a + b) + c, 1 => (a + c) + b, _ => (b + c) + a };
    }

    // A zero or overflowed square gives a zero or infinite span; a subnormal one is still a span.
    private static bool HasMeasurableLength(double squared) => squared > 0 && double.IsFinite(squared);

    private static double SignedTextSlant(double radians) => Math.IEEERemainder(radians, Math.Tau);

    // In a DXF string group "^ " is a caret and "^I" a tab; a bare caret would swallow the next character.
    // Unicode escapes have already been decoded, while %% formatting is kept verbatim.
    private static string EncodeText(string decoded) =>
        decoded.Replace("^", "^ ", StringComparison.Ordinal).Replace("\t", "^I", StringComparison.Ordinal);

    // Decodes the \U+XXXX escapes. fromEscape marks the decoded characters an escape produced; it is null
    // when the text has no escape.
    private static string DecodeUnicodeEscapes(string text, out bool[]? fromEscape)
    {
        fromEscape = null;
        if (text.IndexOf("\\U+", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        var marks = new bool[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            if (TryReadUnicodeEscape(text, i, out char decoded, out int last))
            {
                marks[sb.Length] = true;
                sb.Append(decoded);
                i = last;
            }
            else
            {
                sb.Append(text[i]);
            }
        }

        fromEscape = marks;
        return sb.ToString();
    }

    // Decoding must not create a formatting code the source does not contain: a reader would turn
    // "\U+0025\U+0025d" written as "%%d" into a degree sign, and "\U+005CU+00B0" written as "\U+00B0"
    // into another escape. Only recognized tokens consume characters; a token such as %%%
    // consumes all three percent signs before the reader examines the following character.
    private static bool FormsTokenFromEscape(string decoded, bool[] fromEscape)
    {
        for (int i = 0; i < decoded.Length;)
        {
            int length = 0;
            if (decoded[i] == '%' && i + 2 < decoded.Length && decoded[i + 1] == '%')
            {
                if (char.ToLowerInvariant(decoded[i + 2]) is 'c' or 'd' or 'k' or 'o' or 'p' or 'u' or '%')
                {
                    length = 3;
                }
                else if (i + 5 <= decoded.Length && decoded.AsSpan(i + 2, 3).IndexOfAnyExceptInRange('0', '9') < 0)
                {
                    length = 5;
                }
            }
            else if (TryReadUnicodeEscape(decoded, i, out _, out int last))
            {
                length = last - i + 1;
            }

            for (int j = i; j < i + length; j++)
            {
                if (fromEscape[j])
                {
                    return true;
                }
            }

            i += Math.Max(1, length);
        }

        return false;
    }

    private static bool TryReadUnicodeEscape(string text, int index, out char decoded, out int last)
    {
        if (index + 6 < text.Length
            && text[index] == '\\'
            && text[index + 1] is 'U' or 'u'
            && text[index + 2] == '+'
            && ushort.TryParse(text.AsSpan(index + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
        {
            decoded = (char)code;
            last = index + 6;
            return true;
        }

        decoded = default;
        last = index;
        return false;
    }

    private static bool IsValidEllipse(double[] g)
    {
        // A DXF major axis must lie in the plane; scale independently before the dot product.
        double axisScale = MaxComponent(g[3], g[4], g[5]);
        double normalScale = MaxComponent(g[9], g[10], g[11]);
        if (axisScale == 0 || normalScale == 0 || g[6] is < 1e-6 or > 1
            || Math.Abs(g[7]) > Math.Tau || Math.Abs(g[8]) > Math.Tau)
        {
            return false;
        }

        double ax = g[3] / axisScale, ay = g[4] / axisScale, az = g[5] / axisScale;
        double nx = g[9] / normalScale, ny = g[10] / normalScale, nz = g[11] / normalScale;
        double normProduct = Math.Sqrt((ax * ax + ay * ay + az * az) * (nx * nx + ny * ny + nz * nz));
        return Math.Abs(ax * nx + ay * ny + az * nz) <= 1e-6 * normProduct;
    }

    private static double MaxComponent(double x, double y, double z) =>
        Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));

    private static bool IsUsableNormal(DwgPoint3D? value) =>
        value is not { } normal
        || (double.IsFinite(normal.X) && double.IsFinite(normal.Y) && double.IsFinite(normal.Z)
            && (normal.X != 0 || normal.Y != 0 || normal.Z != 0));

    private static bool CanWriteCurrentColor(DwgHeaderVariables header) =>
        header.CeColorDecoded && header.CeTrueColorRgb is null && header.CeColorIndex is >= 0 and <= 256;

    private static bool CanWriteCurrentLineWeight(DwgHeaderVariables header) =>
        header.CeLWeightDecoded && header.CeLWeight is -3 or -2 or -1 or 0 or 5 or 9 or 13 or 15 or 18 or 20 or 25 or 30 or 35
            or 40 or 50 or 53 or 60 or 70 or 80 or 90 or 100 or 106 or 120 or 140 or 158 or 200 or 211;

    // Elevation is measured along the UCS normal, not necessarily world Z. Keep the
    // whole frame together and leave existing WCS and object coordinates alone.
    private static void WriteModelWorkPlane(Groups dxf, IReadOnlyDictionary<string, object> variables)
    {
        static double Dot(DwgPoint3D a, DwgPoint3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        const double tolerance = 1e-10;
        if (variables.GetValueOrDefault("$UCSORG") is not DwgPoint3D origin
            || !double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z)
            || variables.GetValueOrDefault("$UCSXDIR") is not DwgPoint3D x
            || variables.GetValueOrDefault("$UCSYDIR") is not DwgPoint3D y
            || variables.GetValueOrDefault("$ELEVATION") is not double elevation || !double.IsFinite(elevation))
        {
            return;
        }

        // Positive comparisons also reject NaN and overflowing vector products.
        if (Math.Abs(Dot(x, x) - 1) <= tolerance && Math.Abs(Dot(y, y) - 1) <= tolerance
            && Math.Abs(Dot(x, y)) <= tolerance && IsFiniteElevatedOrigin(origin, x, y, elevation))
        {
            dxf.Pair(9, "$UCSORG"); dxf.Point(10, origin);
            dxf.Pair(9, "$UCSXDIR"); dxf.Point(10, x);
            dxf.Pair(9, "$UCSYDIR"); dxf.Point(10, y);
            dxf.Pair(9, "$ELEVATION"); dxf.Pair(40, elevation);
        }
    }

    // Readers map UCS points with origin + elevation * unit normal, so the elevated origin must be safe
    // for the unit normal as well as for the raw cross product that is stored in the axes.
    private static bool IsFiniteElevatedOrigin(DwgPoint3D origin, DwgPoint3D x, DwgPoint3D y, double elevation)
    {
        double nx = x.Y * y.Z - x.Z * y.Y;
        double ny = x.Z * y.X - x.X * y.Z;
        double nz = x.X * y.Y - x.Y * y.X;
        if (!IsFiniteElevatedPoint(origin, nx, ny, nz, elevation))
        {
            return false;
        }

        double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return length > 0 && double.IsFinite(length)
            && IsFiniteElevatedPoint(origin, nx / length, ny / length, nz / length, elevation);
    }

    // Readers round the normalization differently, so keep the WorldLimit room instead of trying each
    // rounding. The offset needs it too: an origin of the opposite sign can hide an offset at the limit.
    private static bool IsFiniteElevatedPoint(DwgPoint3D origin, double nx, double ny, double nz, double elevation)
    {
        static bool Fits(double start, double offset) =>
            Math.Abs(offset) <= WorldLimit && Math.Abs(start + offset) <= WorldLimit;

        return Fits(origin.X, elevation * nx) && Fits(origin.Y, elevation * ny) && Fits(origin.Z, elevation * nz);
    }

    private static void WriteTables(Groups dxf, Dictionary<string, DwgLayerInfo>.ValueCollection layers)
    {
        // Navisworks expects the standard tables even in a geometry-only AC1021 drawing.
        dxf.Table("VPORT", "28", 0);
        dxf.Pair(0, "ENDTAB");

        dxf.Table("LTYPE", "11", 3);
        WriteLinetype(dxf, "12", "BYBLOCK");
        WriteLinetype(dxf, "13", "BYLAYER");
        WriteLinetype(dxf, "14", "CONTINUOUS");
        dxf.Pair(0, "ENDTAB");

        dxf.Table("LAYER", LayerTable, layers.Count);
        ulong layerHandle = FirstLayerHandle;
        foreach (var layer in layers)
        {
            dxf.Pair(0, "LAYER"); dxf.Handle(5, layerHandle++); dxf.Pair(330, LayerTable);
            dxf.Pair(100, "AcDbSymbolTableRecord"); dxf.Pair(100, "AcDbLayerTableRecord");
            dxf.Pair(2, layer.Name);
            dxf.Pair(70, (layer.IsFrozen ? 1 : 0) | (layer.IsFrozenInNewViewports ? 2 : 0) | (layer.IsLocked ? 4 : 0));
            dxf.Pair(62, (layer.IsOff ? -1 : 1) * (layer.ColorIndex is >= 1 and <= 255 ? layer.ColorIndex : 7));
            dxf.Pair(6, "CONTINUOUS");
            if (layer.TrueColorRgb is <= 0xFFFFFF and uint rgb)
            {
                dxf.Pair(420, (int)rgb);
            }

            if (!layer.IsPlottable)
            {
                dxf.Pair(290, 0);
            }

            // The decoder resolves assigned lineweights to hundredths of a millimetre.
            // An omitted 370 retains the DXF default instead of writing BYLAYER/BYBLOCK on a layer.
            if (layer.LineWeight >= 0)
            {
                dxf.Pair(370, layer.LineWeight);
            }

            dxf.Pair(390, NormalPlotStyle);
        }

        dxf.Pair(0, "ENDTAB");

        dxf.Table("STYLE", "15", 1);
        dxf.Pair(0, "STYLE"); dxf.Pair(5, "16"); dxf.Pair(330, "15");
        dxf.Pair(100, "AcDbSymbolTableRecord"); dxf.Pair(100, "AcDbTextStyleTableRecord");
        dxf.Pair(2, "Standard"); dxf.Pair(70, 0); dxf.Pair(40, 0); dxf.Pair(41, 1);
        dxf.Pair(50, 0); dxf.Pair(71, 0); dxf.Pair(42, 1);
        dxf.Pair(3, "txt"); dxf.Pair(4, string.Empty);
        dxf.Pair(0, "ENDTAB");

        dxf.Table("VIEW", "2A", 0);
        dxf.Pair(0, "ENDTAB");
        dxf.Table("UCS", "2C", 0);
        dxf.Pair(0, "ENDTAB");

        const string appIdTable = "2E";
        dxf.Table("APPID", appIdTable, 1);
        dxf.Pair(0, "APPID"); dxf.Pair(5, "2F"); dxf.Pair(330, appIdTable);
        dxf.Pair(100, "AcDbSymbolTableRecord"); dxf.Pair(100, "AcDbRegAppTableRecord");
        dxf.Pair(2, "ACAD"); dxf.Pair(70, 0);
        dxf.Pair(0, "ENDTAB");

        dxf.Table("DIMSTYLE", "30", 0);
        dxf.Pair(100, "AcDbDimStyleTable");
        dxf.Pair(0, "ENDTAB");

        dxf.Table("BLOCK_RECORD", "1A", 2);
        WriteSpaceRecord(dxf, ModelRecord, "*Model_Space");
        WriteSpaceRecord(dxf, PaperRecord, "*Paper_Space");
        dxf.Pair(0, "ENDTAB");
    }

    private static void WritePrimitiveObjects(Groups dxf)
    {
        const string root = "23", plotStyles = "26";
        dxf.Section("OBJECTS");
        dxf.Pair(0, "DICTIONARY"); dxf.Pair(5, root); dxf.Pair(330, "0");
        dxf.Pair(100, "AcDbDictionary"); dxf.Pair(281, 1);
        dxf.Pair(3, "ACAD_PLOTSTYLENAME"); dxf.Pair(350, plotStyles);

        dxf.Pair(0, "ACDBDICTIONARYWDFLT"); dxf.Pair(5, plotStyles); dxf.Pair(330, root);
        dxf.Pair(100, "AcDbDictionary"); dxf.Pair(281, 1);
        dxf.Pair(3, "Normal"); dxf.Pair(350, NormalPlotStyle);
        dxf.Pair(100, "AcDbDictionaryWithDefault"); dxf.Pair(340, NormalPlotStyle);

        dxf.Pair(0, "ACDBPLACEHOLDER"); dxf.Pair(5, NormalPlotStyle); dxf.Pair(330, plotStyles);
        dxf.EndSection();
    }

    private static void WriteLinetype(Groups dxf, string handle, string name)
    {
        dxf.Pair(0, "LTYPE"); dxf.Pair(5, handle); dxf.Pair(330, "11");
        dxf.Pair(100, "AcDbSymbolTableRecord"); dxf.Pair(100, "AcDbLinetypeTableRecord");
        dxf.Pair(2, name); dxf.Pair(70, 0); dxf.Pair(3, string.Empty); dxf.Pair(72, 65);
        dxf.Pair(73, 0); dxf.Pair(40, 0);
    }

    private static void WriteSpaceRecord(Groups dxf, string handle, string name)
    {
        dxf.Pair(0, "BLOCK_RECORD"); dxf.Pair(5, handle); dxf.Pair(330, "1A");
        dxf.Pair(100, "AcDbSymbolTableRecord"); dxf.Pair(100, "AcDbBlockTableRecord");
        dxf.Pair(2, name);
    }

    private static void WriteSpaceBlock(Groups dxf, string owner, string name, string begin, string end)
    {
        dxf.Pair(0, "BLOCK"); dxf.Pair(5, begin); dxf.Pair(330, owner);
        dxf.Pair(100, "AcDbEntity"); dxf.Pair(8, "0"); dxf.Pair(100, "AcDbBlockBegin");
        dxf.Pair(2, name); dxf.Pair(70, 0); dxf.Vector(10, 0, 0, 0);
        dxf.Pair(3, name); dxf.Pair(1, string.Empty);
        dxf.Pair(0, "ENDBLK"); dxf.Pair(5, end); dxf.Pair(330, owner);
        dxf.Pair(100, "AcDbEntity"); dxf.Pair(8, "0"); dxf.Pair(100, "AcDbBlockEnd");
    }

    private static int WriteEntity(Groups dxf, DwgEntity entity, string layer, string? encodedText)
    {
        var kind = entity.Kind;
        if (kind == DwgEntityKind.Spline)
        {
            WriteSpline(dxf, entity, layer, dxf.NewHandle());
            return 1;
        }

        if (kind == DwgEntityKind.Polyline3d)
        {
            WritePolyline3d(dxf, entity, layer);
            return 1;
        }

        double start = 0, end = 0, sweep = 0, endpointSpan = 0;
        if (kind == DwgEntityKind.Arc)
        {
            var geometry = entity.Geometry!;
            double from = geometry[4], to = geometry[5];
            double delta = to - from;
            double remainder = (double.IsFinite(delta) ? delta : to % Math.Tau - from % Math.Tau) % Math.Tau;
            if (remainder == 0 && delta != 0 && double.IsFinite(delta))
            {
                // The rounded difference is a whole turn. Recover the subtraction's
                // low part using the larger-magnitude operand first (FastTwoSum).
                remainder = (Math.Abs(to) >= Math.Abs(from) ? (to - delta) - from : (-from - delta) + to) % Math.Tau;
            }

            if (remainder == 0)
            {
                // A zero sweep modulo a turn represents a full circle in the DWG model.
                kind = DwgEntityKind.Circle;
            }
            else
            {
                sweep = remainder < 0 ? remainder + Math.Tau : remainder;
                // Keep the small complementary angle before adding a whole turn.
                endpointSpan = Math.Abs(Math.IEEERemainder(remainder, Math.Tau));
                start = ToDegrees(geometry[4]);
                end = ToDegrees(geometry[5]);
                if (sweep <= Math.PI && start == end)
                {
                    return 0; // A short arc cannot be represented by these DXF angles.
                }
            }
        }

        DwgPoint3D? circularNormal = entity.CircularExtrusion;
        double[]? circularCenter = null;
        if (kind is DwgEntityKind.Circle or DwgEntityKind.Arc && circularNormal is { } storedCircleNormal
            && !TryPlaceCircularEntity(entity.Geometry!, storedCircleNormal, start, end, sweep, endpointSpan,
                out circularNormal, out circularCenter))
        {
            return 0;
        }

        // Some readers collapse nearly coincident angles to zero sweep, using
        // relative comparisons. Allow for that across the full 0–360° range.
        const double angleTolerance = 1e-6;
        if (kind == DwgEntityKind.Arc && sweep > Math.PI
            && Math.Abs(Math.IEEERemainder(end - start, 360)) <= angleTolerance)
        {
            double middle = (start + sweep * (90 / Math.PI)) % 360;
            WritePrimitive(dxf, entity, layer, dxf.NewHandle(), kind, start, middle, circularNormal: circularNormal,
                circularCenter: circularCenter);
            WritePrimitive(dxf, entity, layer, dxf.NewHandle(), kind, middle, end, circularNormal: circularNormal,
                circularCenter: circularCenter);
            return 2;
        }

        if (kind == DwgEntityKind.Ellipse)
        {
            var geometry = entity.Geometry!;
            start = geometry[7];
            end = geometry[8];
            double startPhase = Math.IEEERemainder(start, Math.Tau);
            double endPhase = Math.IEEERemainder(end, Math.Tau);
            double signedGap = endPhase - startPhase;
            // Compute the local gap at the phase boundary without subtracting a full turn
            // from an already rounded difference.
            if (signedGap > Math.PI)
                signedGap = (endPhase - Math.PI) - (startPhase + Math.PI);
            else if (signedGap < -Math.PI)
                signedGap = (endPhase + Math.PI) - (startPhase - Math.PI);

            // Some DXF readers treat near-coincident parameters as a zero sweep.
            // The tolerance covers relative comparisons across the 0–2π range.
            if (signedGap == 0)
            {
                start = 0;
                end = Math.Tau;
            }
            else if (signedGap > 0 && signedGap <= EllipseParameterTolerance)
            {
                return 0;
            }
            else if (signedGap < 0 && signedGap >= -EllipseParameterTolerance)
            {
                double middle = (startPhase + (Math.Tau + signedGap) / 2) % Math.Tau;
                if (middle < 0) middle += Math.Tau;
                WritePrimitive(dxf, entity, layer, dxf.NewHandle(), kind, start, middle);
                WritePrimitive(dxf, entity, layer, dxf.NewHandle(), kind, middle, end);
                return 2;
            }
        }

        SolidPlacement? solid = null;
        if (kind == DwgEntityKind.Solid && entity.SolidExtrusion is { } solidExtrusion)
        {
            // Decide the written extrusion and corners before any group is written, so an
            // entity that cannot be read back safely is counted as invalid.
            solid = PlaceSolid(entity.Geometry!, solidExtrusion);
            if (solid is null)
            {
                return 0;
            }
        }

        DwgPoint3D? polylineNormal = null;
        if (kind == DwgEntityKind.Polyline && !TryPreparePolylineNormal(entity, out polylineNormal))
            return 0;

        if (kind == DwgEntityKind.Polyline && entity.TypeCode == 0x0F)
        {
            WritePolyline2d(dxf, entity, layer, polylineNormal);
            return 1;
        }

        WritePrimitive(dxf, entity, layer, dxf.NewHandle(), kind, start, end, solid, encodedText, polylineNormal, circularNormal,
            circularCenter);
        return 1;
    }

    private static bool TryPreparePolylineNormal(DwgEntity entity, out DwgPoint3D? polylineNormal)
    {
        polylineNormal = null;
        if (entity.PolylineExtrusion is { } storedNormal)
        {
            // DXF readers normalize extrusion differently. At the arbitrary-axis cutoff,
            // a rounding difference can rotate the entire polyline into another OCS basis.
            var source = RenormalizeDirection(storedNormal.X, storedNormal.Y, storedNormal.Z);
            bool worldY = UsesWorldYAxis(source.X, source.Y);
            if (!TryStabilizeOcsDirection(UnitDirection(storedNormal.X, storedNormal.Y, storedNormal.Z),
                    worldY, preserveBasis: true, out var written, out bool adjusted))
            {
                return false;
            }

            if (!adjusted && NormalizesToOcsAxisInEveryOrder(storedNormal.X, storedNormal.Y, storedNormal.Z, worldY))
            {
                // Keep a stored extrusion as written when every reader normalization of that
                // triple, not only of the unit direction, selects the same OCS axis. Readers
                // then normalize it once from the stored drawing instead of re-normalizing a
                // rounded unit direction, which would move distant vertices on a rounding
                // difference. Otherwise the checked unit direction is written.
                written = (storedNormal.X, storedNormal.Y, storedNormal.Z);
            }

            if (!HasSafePolylineVertices(entity.Geometry!, source, written))
            {
                return false;
            }

            polylineNormal = new DwgPoint3D(written.X, written.Y, written.Z);
        }

        return true;
    }

    private static void WriteSpline(Groups dxf, DwgEntity entity, string layer, ulong handle)
    {
        var spline = entity.Spline!;
        bool rational = spline.IsRational || spline.Weights?.Any(weight => weight is not 1) == true;
        BeginModelEntity(dxf, entity, layer, handle, "SPLINE");
        dxf.Pair(100, "AcDbSpline");
        dxf.Pair(70, (rational ? 4 : 0) | (spline.IsClosed ? 1 : 0));
        dxf.Pair(71, spline.Degree);
        dxf.Pair(72, spline.Knots.Count);
        dxf.Pair(73, spline.ControlPoints.Count);
        dxf.Pair(74, 0); // Control-point representation, not an interpolated fit-point spline.
        dxf.Pair(42, spline.KnotTolerance!.Value);
        dxf.Pair(43, spline.ControlTolerance!.Value);
        foreach (double knot in spline.Knots) dxf.Pair(40, knot);
        if (rational)
        {
            for (int i = 0; i < spline.ControlPoints.Count; i++) dxf.Pair(41, spline.Weights?[i] ?? 1.0);
        }

        foreach (var point in spline.ControlPoints) dxf.Vector(10, point.X, point.Y, point.Z);
    }

    private static void WritePolyline2d(Groups dxf, DwgEntity entity, string layer, DwgPoint3D? normal)
    {
        var geometry = entity.Geometry!;
        ulong polylineHandle = dxf.NewHandle();
        BeginModelEntity(dxf, entity, layer, polylineHandle, "POLYLINE");
        dxf.Pair(100, "AcDb2dPolyline");
        dxf.Pair(66, 1);
        dxf.Vector(10, 0, 0, geometry[1]);
        dxf.Pair(70, (int)(entity.Polyline2dFlags ?? (uint)geometry[0]));
        var defaults = entity.PolylineDefaultWidths.GetValueOrDefault();
        dxf.Pair(40, defaults.X);
        dxf.Pair(41, defaults.Y);
        dxf.Pair(39, entity.PolylineThickness);
        if (entity.Polyline2dCurveType is uint curveType and > 0)
        {
            dxf.Pair(75, (int)curveType);
        }

        if (normal is { } extrusion)
            dxf.Vector(210, extrusion.X, extrusion.Y, extrusion.Z);

        var children = entity.Polyline2dChildHandles ?? entity.AssembledChildHandles;
        for (int i = 2; i < geometry.Length; i += 3)
        {
            BeginOwnedEntity(dxf, "VERTEX", polylineHandle, layer,
                SourceVertex(dxf, entity, children, (i - 2) / 3)?.Transparency);
            dxf.Pair(100, "AcDbVertex"); dxf.Pair(100, "AcDb2dVertex");
            dxf.Vector(10, geometry[i], geometry[i + 1], 0);
            var widths = entity.PolylineVertexWidths?[(i - 2) / 3] ?? default;
            dxf.Pair(40, widths.X);
            dxf.Pair(41, widths.Y);
            dxf.Pair(42, geometry[i + 2]);
            dxf.Pair(70, entity.Polyline2dVertexFlags?[(i - 2) / 3] ?? 0);
        }

        BeginOwnedEntity(dxf, "SEQEND", polylineHandle, layer);
    }

    private static void WritePolyline3d(Groups dxf, DwgEntity entity, string layer)
    {
        var geometry = entity.Geometry!;
        ulong polylineHandle = dxf.NewHandle();
        BeginModelEntity(dxf, entity, layer, polylineHandle, "POLYLINE");
        dxf.Pair(100, "AcDb3dPolyline");
        dxf.Pair(66, 1); // Readers use this legacy flag to recognize the following sequence.
        dxf.Vector(10, 0, 0, 0);
        dxf.Pair(70, 8 | (int)geometry[0]);

        var children = entity.Polyline3dChildHandles ?? entity.AssembledChildHandles;
        for (int i = 1; i < geometry.Length; i += 3)
        {
            BeginOwnedEntity(dxf, "VERTEX", polylineHandle, layer,
                SourceVertex(dxf, entity, children, (i - 1) / 3)?.Transparency);
            dxf.Pair(100, "AcDbVertex"); dxf.Pair(100, "AcDb3dPolylineVertex");
            dxf.Vector(10, geometry[i], geometry[i + 1], geometry[i + 2]);
            dxf.Pair(70, 32);
        }

        BeginOwnedEntity(dxf, "SEQEND", polylineHandle, layer);
    }

    /// <summary>Starts a VERTEX, ATTRIB or SEQEND record that belongs to another entity.</summary>
    private static void BeginOwnedEntity(Groups dxf, string type, ulong owner, string layer, uint? transparency = null)
    {
        dxf.Pair(0, type); dxf.Handle(5, dxf.NewHandle()); dxf.Handle(330, owner);
        dxf.Pair(100, "AcDbEntity");
        if (dxf.Placement is { IsPaperSpace: true })
        {
            dxf.Pair(67, 1);
        }

        dxf.Pair(8, layer);
        WriteTransparency(dxf, transparency);
    }

    /// <summary>
    /// The VERTEX record at <paramref name="index"/> of the child list of <paramref name="parent"/>,
    /// or null when it is not known.
    /// </summary>
    private static DwgEntity? SourceVertex(Groups dxf, DwgEntity parent, ulong[]? children, int index) =>
        children is not null && index < children.Length && dxf.Entities.TryGetValue(children[index], out var child)
            && child.Kind == DwgEntityKind.Vertex && (child.OwnerHandle is null || child.OwnerHandle == parent.Handle)
            ? child
            : null;

    private static void WriteTransparency(Groups dxf, uint? stored)
    {
        // DWG ENC method 3 has the same opacity byte as DXF method 2.
        if (stored is >= 0x03000000 and <= 0x030000FF)
        {
            stored = 0x02000000u | (stored.Value & 0xFFu);
        }

        // BYLAYER is the absence of group 440. A literal zero can render as fully transparent.
        // Preserve BYBLOCK and explicit alpha, including explicit alpha zero.
        if (stored is uint transparency && transparency is 0x01000000 or >= 0x02000000 and <= 0x020000FF)
        {
            dxf.Pair(440, (int)transparency);
        }
    }

    private static void BeginModelEntity(Groups dxf, DwgEntity entity, string layer, ulong handle, string type)
    {
        dxf.Pair(0, type); dxf.Handle(5, handle);
        if (dxf.Placement?.Reactors is { } reactors)
        {
            dxf.Pair(102, "{ACAD_REACTORS");
            foreach (ulong reactor in reactors)
            {
                dxf.Handle(330, reactor);
            }

            dxf.Pair(102, "}");
        }

        dxf.Handle(330, dxf.Placement?.Owner ?? ModelRecordHandle);
        dxf.Pair(100, "AcDbEntity");
        if (dxf.Placement is { IsPaperSpace: true })
        {
            dxf.Pair(67, 1);
        }

        dxf.Pair(8, layer);
        // The whole-drawing writer resolves names against its own table. The partial
        // writer declares only built-ins; omit group 6 for BYLAYER and unavailable patterns.
        string? linetype = dxf.Placement is { } placement ? placement.Linetype : entity.LinetypeSource switch
        {
            DwgLinetypeSource.ByBlock => "BYBLOCK",
            DwgLinetypeSource.Continuous => "CONTINUOUS",
            DwgLinetypeSource.Explicit when string.Equals(entity.Linetype?.Name, "Continuous", StringComparison.OrdinalIgnoreCase)
                => "CONTINUOUS",
            _ => null,
        };
        if (linetype is not null)
        {
            dxf.Pair(6, linetype);
        }

        if (entity.IsInvisible)
        {
            dxf.Pair(60, 1);
        }

        if (entity.ColorIndex is >= 0 and <= 255)
        {
            dxf.Pair(62, entity.ColorIndex);
        }

        if (entity.TrueColorRgb is <= 0xFFFFFF and uint rgb)
        {
            dxf.Pair(420, (int)rgb);
        }

        WriteTransparency(dxf, entity.Transparency);

        if (entity.LineWeight is short weight && weight != -1)
        {
            dxf.Pair(370, weight);
        }

        if (entity.LineTypeScale > 0 && entity.LineTypeScale != 1 && double.IsFinite(entity.LineTypeScale))
        {
            dxf.Pair(48, entity.LineTypeScale);
        }
    }

    private static void WritePrimitive(Groups dxf, DwgEntity entity, string layer, ulong handle,
        DwgEntityKind kind, double start, double end, SolidPlacement? solid = null, string? encodedText = null,
        DwgPoint3D? polylineNormal = null, DwgPoint3D? circularNormal = null, double[]? circularCenter = null)
    {
        var geometry = entity.Geometry!;
        var (type, subclass) = kind switch
        {
            DwgEntityKind.Line => ("LINE", "AcDbLine"),
            DwgEntityKind.Point => ("POINT", "AcDbPoint"),
            DwgEntityKind.Circle => ("CIRCLE", "AcDbCircle"),
            DwgEntityKind.Polyline => ("LWPOLYLINE", "AcDbPolyline"),
            DwgEntityKind.Ellipse => ("ELLIPSE", "AcDbEllipse"),
            DwgEntityKind.Ray => ("RAY", "AcDbRay"),
            DwgEntityKind.XLine => ("XLINE", "AcDbXline"),
            DwgEntityKind.Face3d => ("3DFACE", "AcDbFace"),
            DwgEntityKind.Text => ("TEXT", "AcDbText"),
            DwgEntityKind.MText => ("MTEXT", "AcDbMText"),
            DwgEntityKind.Solid => (entity.TypeCode == 0x1F ? "SOLID" : "TRACE", "AcDbTrace"),
            _ => ("ARC", "AcDbCircle"),
        };
        BeginModelEntity(dxf, entity, layer, handle, type);

        dxf.Pair(100, subclass);
        if (kind == DwgEntityKind.Text)
        {
            WriteTextGroups(dxf, entity, geometry, encodedText!, "Standard");
            return;
        }

        if (kind == DwgEntityKind.MText)
        {
            var layout = entity.MTextLayout!.Value;
            dxf.Vector(10, geometry[0], geometry[1], geometry[2]);
            dxf.Pair(40, geometry[3]); dxf.Pair(41, geometry[5]);
            dxf.Pair(71, (int)geometry[6]); dxf.Pair(72, (int)layout.DrawingDirection);
            WriteMTextChunks(dxf, encodedText!); dxf.Pair(7, "Standard");
            if (entity.MTextExtrusion is { } normal)
                WriteUnitDirection(dxf, 210, normal.X, normal.Y, normal.Z);
            var direction = MTextBaseline(entity, geometry);
            WriteUnitDirection(dxf, 11, direction.X, direction.Y, direction.Z);
            dxf.Pair(73, (int)layout.LineSpacingStyle); dxf.Pair(44, layout.LineSpacingFactor);
            WriteMTextBackground(dxf, entity.MTextBackground);
            return;
        }

        if (kind == DwgEntityKind.Polyline)
        {
            dxf.Pair(90, (geometry.Length - 2) / 3);
            dxf.Pair(70, (int)geometry[0] | (entity.LwPolylineLinetypeGeneration ? 128 : 0));
            dxf.Pair(38, geometry[1]);
            var appearance = entity.LwPolylineAppearance;
            var widths = appearance?.VertexWidths;
            bool variableWidth = widths is not null && widths.Any(w => w.X != 0 || w.Y != 0);
            if (!variableWidth && appearance is { ConstantWidth: not 0 })
            {
                dxf.Pair(43, appearance.ConstantWidth);
            }

            if (appearance is { Thickness: not 0 })
            {
                dxf.Pair(39, appearance.Thickness);
            }

            for (int i = 2; i < geometry.Length; i += 3)
            {
                dxf.Pair(10, geometry[i]);
                dxf.Pair(20, geometry[i + 1]);
                if (variableWidth)
                {
                    var width = widths![(i - 2) / 3];
                    dxf.Pair(40, width.X);
                    dxf.Pair(41, width.Y);
                }

                if (geometry[i + 2] != 0)
                {
                    dxf.Pair(42, geometry[i + 2]);
                }
            }

            if (polylineNormal is { } extrusion)
            {
                dxf.Vector(210, extrusion.X, extrusion.Y, extrusion.Z);
            }

            return;
        }

        bool usableLinePointExtrusion = entity.Kind is DwgEntityKind.Line or DwgEntityKind.Point
            && IsUsableNormal(entity.LinePointExtrusion);
        if (usableLinePointExtrusion && entity.LinePointThickness != 0 && double.IsFinite(entity.LinePointThickness))
        {
            dxf.Pair(39, entity.LinePointThickness);
        }

        var corners = solid?.Corners ?? circularCenter ?? geometry;
        dxf.Vector(10, corners[0], corners[1], corners[2]);
        if (kind is DwgEntityKind.Line or DwgEntityKind.Point)
        {
            if (kind == DwgEntityKind.Line)
            {
                dxf.Vector(11, geometry[3], geometry[4], geometry[5]);
            }

            if (usableLinePointExtrusion && entity.LinePointExtrusion is { } linePointNormal)
            {
                WriteUnitDirection(dxf, 210, linePointNormal.X, linePointNormal.Y, linePointNormal.Z);
            }

            if (kind == DwgEntityKind.Point && entity.PointRotation != 0 && double.IsFinite(entity.PointRotation))
            {
                dxf.Pair(50, ToDegrees(entity.PointRotation));
            }
        }
        else if (kind is DwgEntityKind.Face3d or DwgEntityKind.Solid)
        {
            for (int i = 1; i < 4; i++)
            {
                dxf.Vector(10 + i, corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
            }

            int invisibleEdges = entity.FaceInvisibleEdges & 0x0F;
            if (kind == DwgEntityKind.Face3d && invisibleEdges != 0)
            {
                dxf.Pair(70, invisibleEdges);
            }

            if (kind == DwgEntityKind.Solid)
            {
                if (entity.SolidThickness != 0)
                {
                    dxf.Pair(39, entity.SolidThickness);
                }

                if (solid is { } placement)
                {
                    dxf.Vector(210, placement.Normal.X, placement.Normal.Y, placement.Normal.Z);
                }
            }
        }
        else if (kind is DwgEntityKind.Ray or DwgEntityKind.XLine)
        {
            WriteUnitDirection(dxf, 11, geometry[3], geometry[4], geometry[5]);
        }
        else if (kind == DwgEntityKind.Ellipse)
        {
            dxf.Vector(11, geometry[3], geometry[4], geometry[5]);
            WriteUnitDirection(dxf, 210, geometry[9], geometry[10], geometry[11]);
            dxf.Pair(40, geometry[6]);
            dxf.Pair(41, start);
            dxf.Pair(42, end);
        }
        else if (kind is DwgEntityKind.Circle or DwgEntityKind.Arc)
        {
            if (entity.CircularThickness != 0 && double.IsFinite(entity.CircularThickness))
            {
                dxf.Pair(39, entity.CircularThickness);
            }
            dxf.Pair(40, geometry[3]);
            if (circularNormal is { } normal)
            {
                dxf.Vector(210, normal.X, normal.Y, normal.Z);
            }

            if (kind == DwgEntityKind.Arc)
            {
                dxf.Pair(100, "AcDbArc");
                dxf.Pair(50, start);
                dxf.Pair(51, end);
            }
        }
    }

    private static bool TryPlaceCircularEntity(double[] geometry, DwgPoint3D stored,
        double start, double end, double sweep, double endpointSpan,
        out DwgPoint3D? normal, out double[]? center)
    {
        normal = stored;
        center = null;
        var source = RenormalizeDirection(stored.X, stored.Y, stored.Z);
        if (Math.Abs(MaxComponent(source.X, source.Y, 0) - OcsAxisCutoff) > OcsAxisNudge)
        {
            return true;
        }

        // The center and arc phase are stored in OCS. A reader picking the other
        // arbitrary axis can move the center and rotate the arc even with the same plane.
        bool worldY = UsesWorldYAxis(source.X, source.Y);
        if (HasConsistentOcsAxis(stored.X, stored.Y, stored.Z, worldY))
        {
            return true;
        }

        if (!TryStabilizeOcsDirection(source, worldY, preserveBasis: true, out var written, out _))
        {
            return false;
        }

        var readback = RenormalizeDirection(written.X, written.Y, written.Z);
        var sourceX = OcsXAxis(source.X, source.Y, source.Z);
        var sourceY = OcsYAxis(source, sourceX);
        var readX = OcsXAxis(readback.X, readback.Y, readback.Z);
        var readY = OcsYAxis(readback, readX);
        double x = geometry[0], y = geometry[1], z = geometry[2], radius = geometry[3];
        double limit = CircularDisplacementRatio * radius;
        // Estimate the change before rounding large world coordinates. Reserve a
        // roundoff budget for readers that normalize the normal or cross-products
        // differently, and for the final coordinate products and sums.
        var centerDelta = (X: CenterDelta(sourceX.X, sourceY.X, source.X, readX.X, readY.X, readback.X),
            Y: CenterDelta(sourceX.Y, sourceY.Y, source.Y, readX.Y, readY.Y, readback.Y),
            Z: CenterDelta(sourceX.Z, sourceY.Z, source.Z, readX.Z, readY.Z, readback.Z));
        // Re-express the center in the basis a reader derives from the written direction, so arcs stay
        // joined to adjoining geometry. The new basis only tilts the plane; its in-plane rotation is
        // at roundoff level, so the arc angles keep their values.
        double newX = x - Dot(centerDelta, readX);
        double newY = y - Dot(centerDelta, readY);
        double newZ = z - Dot(centerDelta, readback);
        var rounding = WorldPoint(newX - x, newY - y, newZ - z, readX, readY, readback);
        centerDelta = (centerDelta.X + rounding.X, centerDelta.Y + rounding.Y, centerDelta.Z + rounding.Z);
        (x, y, z) = (newX, newY, newZ);

        const double readbackRoundoff = 4e-15;
        double centerRoundoff = readbackRoundoff * Math.Abs(x) + readbackRoundoff * Math.Abs(y)
            + readbackRoundoff * Math.Abs(z);
        if (!HasSafeWorldComponent(x * readX.X, y * readY.X, z * readback.X, radius)
            || !HasSafeWorldComponent(x * readX.Y, y * readY.Y, z * readback.Y, radius)
            || !HasSafeWorldComponent(x * readX.Z, y * readY.Z, z * readback.Z, radius)
            || !(Length(centerDelta.X, centerDelta.Y, centerDelta.Z) <= limit - centerRoundoff))
        {
            return false;
        }

        if (endpointSpan > 0)
        {
            // Both short arcs and nearly full arcs can have closely spaced outer
            // endpoints. Bound movement by their chord, even when the arc is split.
            // Keep the radius-relative placement limit, with an additional chord
            // limit of one part per million for short arcs and one percent for
            // nearly full arcs. This avoids demanding sub-roundoff accuracy for
            // a tiny opening while still bounding the displacement at both joins.
            const double openingDisplacementRatio = 1e-2;
            double chordRatio = sweep <= Math.PI ? CircularDisplacementRatio : openingDisplacementRatio;
            double endpointLimit = Math.Min(limit, radius * (2 * chordRatio * Math.Sin(endpointSpan / 2)));
            if (!EndpointWithinLimit(geometry[4], start, endpointLimit)
                || !EndpointWithinLimit(geometry[5], end, endpointLimit))
            {
                return false;
            }
        }

        normal = new DwgPoint3D(written.X, written.Y, written.Z);
        center = [x, y, z];
        return true;

        double CenterDelta(double sx, double sy, double sz, double wx, double wy, double wz) =>
            x * (wx - sx) + y * (wy - sy) + z * (wz - sz);

        bool EndpointWithinLimit(double original, double degrees, double tolerance)
        {
            double serialized = degrees * (Math.PI / 180);
            original %= Math.Tau;
            double oldCos = Math.Cos(original), oldSin = Math.Sin(original);
            double newCos = Math.Cos(serialized), newSin = Math.Sin(serialized);
            double radialRoundoff = (2 * readbackRoundoff) * radius;
            // Keep the radial offset separate from the distant center as well.
            return Length(
                centerDelta.X + RadialDelta(sourceX.X, sourceY.X, readX.X, readY.X),
                centerDelta.Y + RadialDelta(sourceX.Y, sourceY.Y, readX.Y, readY.Y),
                centerDelta.Z + RadialDelta(sourceX.Z, sourceY.Z, readX.Z, readY.Z))
                <= tolerance - centerRoundoff - radialRoundoff;

            double RadialDelta(double sx, double sy, double wx, double wy) =>
                radius * (oldCos * (wx - sx) + oldSin * (wy - sy)
                    + (newCos - oldCos) * wx + (newSin - oldSin) * wy);
        }

        static double Length(double x, double y, double z) => double.Hypot(x, double.Hypot(y, z));

        static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    }

    private static void WriteTextGroups(Groups dxf, DwgEntity entity, double[] geometry, string encodedText, string style)
    {
        WriteTextLine(dxf, entity.TextPlacement!, geometry, entity.TextExtrusion, encodedText, style);
        dxf.Pair(100, "AcDbText"); dxf.Pair(73, (int)geometry[8]);
    }

    /// <summary>Writes the groups that TEXT, ATTRIB and ATTDEF have in common, after <see cref="IsValidTextLine"/>.</summary>
    private static void WriteTextLine(Groups dxf, DwgTextPlacement placement, double[] geometry, DwgPoint3D? extrusion,
        string encodedText, string style)
    {
        if (placement.Thickness != 0)
        {
            dxf.Pair(39, placement.Thickness);
        }

        dxf.Point(10, placement.Insert);
        dxf.Pair(40, geometry[3]); dxf.Pair(1, encodedText);
        dxf.Pair(50, ToDegrees(geometry[4])); dxf.Pair(41, geometry[5]);
        dxf.Pair(51, SignedTextSlant(geometry[6]) * (180 / Math.PI)); dxf.Pair(7, style);
        dxf.Pair(71, placement.GenerationFlags); dxf.Pair(72, (int)geometry[7]);
        if ((geometry[7] != 0 || geometry[8] != 0) && placement.Alignment is { } align)
        {
            dxf.Point(11, align);
        }

        if (extrusion is { } textNormal)
        {
            var normal = RenormalizeDirection(textNormal.X, textNormal.Y, textNormal.Z);
            dxf.Vector(210, normal.X, normal.Y, normal.Z);
        }
    }

    private static void WriteUnitDirection(Groups dxf, int code, double x, double y, double z)
    {
        var unit = UnitDirection(x, y, z);
        dxf.Vector(code, unit.X, unit.Y, unit.Z);
    }

    private static (double X, double Y, double Z) UnitDirection(double x, double y, double z)
    {
        double squared = x * x + y * y + z * z;
        if (double.IsNormal(squared))
        {
            // Keep the stored components of an already-unit normal: dividing it by a rounded
            // length can move a component across the 1/64 OCS arbitrary-axis cutoff.
            if (Math.Abs(squared - 1.0) <= 1e-12)
            {
                return (x, y, z);
            }

            double directLength = Math.Sqrt(squared);
            return (x / directLength, y / directLength, z / directLength);
        }

        return ScaleNormalize(x, y, z);
    }

    private static (double X, double Y, double Z) RenormalizeDirection(double x, double y, double z)
    {
        double squared = x * x + y * y + z * z;
        if (double.IsNormal(squared))
        {
            double directLength = Math.Sqrt(squared);
            return (x / directLength, y / directLength, z / directLength);
        }

        return ScaleNormalize(x, y, z);
    }

    private static (double X, double Y, double Z) ScaleNormalize(double x, double y, double z)
    {
        // Scale first so squaring the components cannot overflow or underflow the norm.
        double scale = MaxComponent(x, y, z);
        x /= scale;
        y /= scale;
        z /= scale;
        double length = Math.Sqrt(x * x + y * y + z * z);
        return (x / length, y / length, z / length);
    }

    private readonly record struct SolidPlacement((double X, double Y, double Z) Normal, double[] Corners);

    private static SolidPlacement? PlaceSolid(double[] geometry, DwgPoint3D storedNormal)
    {
        var source = RenormalizeDirection(storedNormal.X, storedNormal.Y, storedNormal.Z);
        bool worldY = UsesWorldYAxis(source.X, source.Y);
        if (!TryStabilizeOcsDirection(
                UnitDirection(storedNormal.X, storedNormal.Y, storedNormal.Z), worldY,
                preserveBasis: false, out var written, out bool adjusted))
        {
            // No unit direction near the stored one selects the same OCS axis for every reader.
            return null;
        }

        if (written is (1 or -1, 0, 0) or (0, 1 or -1, 0) or (0, 0, 1 or -1))
        {
            // This basis only permutes or negates coordinates that are already finite.
            return new SolidPlacement(written, geometry);
        }

        var readback = RenormalizeDirection(written.X, written.Y, written.Z);
        var targetX = OcsXAxis(readback.X, readback.Y, readback.Z);
        var targetY = OcsYAxis(readback, targetX);
        if (adjusted)
        {
            // Re-express the corners in the basis a reader derives from the adjusted direction.
            var corners = (double[])geometry.Clone();
            var sourceX = OcsXAxis(source.X, source.Y, source.Z);
            var sourceY = OcsYAxis(source, sourceX);
            for (int i = 0; i < 4; i++)
            {
                double x = geometry[3 * i], y = geometry[3 * i + 1], z = geometry[3 * i + 2];
                double wx = x * sourceX.X + y * sourceY.X + z * source.X;
                double wy = x * sourceX.Y + y * sourceY.Y + z * source.Y;
                double wz = x * sourceX.Z + y * sourceY.Z + z * source.Z;
                corners[3 * i] = wx * targetX.X + wy * targetX.Y + wz * targetX.Z;
                corners[3 * i + 1] = wx * targetY.X + wy * targetY.Y + wz * targetY.Z;
                corners[3 * i + 2] = wx * readback.X + wy * readback.Y + wz * readback.Z;
            }

            if (HasSafeWorldCorners(corners, targetX, targetY, readback))
            {
                return new SolidPlacement(written, corners);
            }
        }

        // If the reprojection overflows, the original corners are an approximation with the
        // same OCS axis. Keep them only if they too are safe with the written extrusion.
        return HasSafeWorldCorners(geometry, targetX, targetY, readback)
            ? new SolidPlacement(written, geometry)
            : null;
    }

    private static bool HasSafePolylineVertices(double[] geometry, (double X, double Y, double Z) source,
        (double X, double Y, double Z) written)
    {
        // Readers may normalize the written extrusion. Check the world vertices they derive
        // from that basis before writing any groups, so unsafe geometry counts as invalid.
        if (written is (1 or -1, 0, 0) or (0, 1 or -1, 0) or (0, 0, 1 or -1))
        {
            // This basis only permutes or negates coordinates that are already finite.
            return true;
        }

        var readback = RenormalizeDirection(written.X, written.Y, written.Z);
        var xAxis = OcsXAxis(readback.X, readback.Y, readback.Z);
        var yAxis = OcsYAxis(readback, xAxis);
        var sourceX = OcsXAxis(source.X, source.Y, source.Z);
        var sourceY = OcsYAxis(source, sourceX);
        double elevation = geometry[1];
        double firstDisplacement = 0, previousDisplacement = 0;
        for (int i = 2; i < geometry.Length; i += 3)
        {
            double x = geometry[i], y = geometry[i + 1];
            if (!HasSafeWorldComponent(x * xAxis.X, y * yAxis.X, elevation * readback.X)
                || !HasSafeWorldComponent(x * xAxis.Y, y * yAxis.Y, elevation * readback.Y)
                || !HasSafeWorldComponent(x * xAxis.Z, y * yAxis.Z, elevation * readback.Z))
            {
                return false;
            }

            var original = WorldPoint(x, y, elevation, sourceX, sourceY, source);
            var moved = WorldPoint(x, y, elevation, xAxis, yAxis, readback);
            double displacement = Math.Max(ComponentDisplacement(original.X, moved.X),
                Math.Max(ComponentDisplacement(original.Y, moved.Y), ComponentDisplacement(original.Z, moved.Z)));
            if (i == 2)
            {
                firstDisplacement = displacement;
            }
            else if (!(Math.Max(previousDisplacement, displacement) <= SegmentDisplacementLimit(geometry, i - 3, i)))
            {
                return false;
            }
            previousDisplacement = displacement;
        }

        return geometry[0] == 0 || Math.Max(previousDisplacement, firstDisplacement)
            <= SegmentDisplacementLimit(geometry, geometry.Length - 3, 2);

        // Proportional XY components can still round to slightly different basis vectors.
        // Allow roundoff per world component, not relative to the distance from the origin.
        static double ComponentDisplacement(double original, double moved) =>
            Math.Abs(moved - original) - 4e-16 * Math.Abs(original);
    }

    private static double SegmentDisplacementLimit(double[] geometry, int a, int b)
    {
        // The OCS chord has the same length in world space, without the loss of precision
        // from subtracting distant world points. Scale before taking the norm to avoid overflow.
        return Math.Max(OcsDisplacementRatio,
            double.Hypot(ScaledDifference(geometry[a], geometry[b]), ScaledDifference(geometry[a + 1], geometry[b + 1])));

        static double ScaledDifference(double a, double b)
        {
            double difference = a - b;
            return double.IsFinite(difference) ? difference * OcsDisplacementRatio
                : a * OcsDisplacementRatio - b * OcsDisplacementRatio;
        }
    }

    private static (double X, double Y, double Z) WorldPoint(double x, double y, double z,
        (double X, double Y, double Z) xAxis, (double X, double Y, double Z) yAxis,
        (double X, double Y, double Z) normal) =>
        (x * xAxis.X + y * yAxis.X + z * normal.X,
         x * xAxis.Y + y * yAxis.Y + z * normal.Y,
         x * xAxis.Z + y * yAxis.Z + z * normal.Z);

    private static bool HasSafeWorldCorners(double[] corners, (double X, double Y, double Z) xAxis,
        (double X, double Y, double Z) yAxis, (double X, double Y, double Z) normal)
    {
        for (int i = 0; i < 4; i++)
        {
            double x = corners[3 * i], y = corners[3 * i + 1], z = corners[3 * i + 2];
            double scale = MaxComponent(x, y, z);
            if (scale <= double.MaxValue / 4)
            {
                continue;
            }

            if (!double.IsFinite(scale)
                || !HasSafeWorldComponent(x * xAxis.X, y * yAxis.X, z * normal.X)
                || !HasSafeWorldComponent(x * xAxis.Y, y * yAxis.Y, z * normal.Y)
                || !HasSafeWorldComponent(x * xAxis.Z, y * yAxis.Z, z * normal.Z))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasSafeWorldComponent(double a, double b, double c, double reach = 0)
    {
        // Leave room for readers that round the basis differently or use an almost-unit
        // extrusion as written. Check partial sums too: readers can add in a different order.
        // The reach is the distance a text outline extends beyond the point (zero for a corner).
        return Math.Abs(a + b) + reach <= WorldLimit && Math.Abs(a + c) + reach <= WorldLimit
            && Math.Abs(b + c) + reach <= WorldLimit && Math.Abs(a + b + c) + reach <= WorldLimit;
    }

    private static bool TryStabilizeOcsDirection((double X, double Y, double Z) direction, bool worldY,
        bool preserveBasis, out (double X, double Y, double Z) stable, out bool adjusted)
    {
        stable = direction;
        adjusted = false;
        if (HasStableOcsAxis(direction.X, direction.Y, direction.Z, worldY)
            || (preserveBasis && HasConsistentOcsAxis(direction.X, direction.Y, direction.Z, worldY)))
        {
            return true;
        }

        const double lower = OcsAxisCutoff - OcsAxisNudge;
        const double upper = OcsAxisCutoff + OcsAxisNudge;
        adjusted = true;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            double x = stable.X, y = stable.Y, z = stable.Z;
            if (worldY)
            {
                if (Math.Abs(x) >= lower)
                {
                    x = Math.CopySign(lower, x);
                }

                if (Math.Abs(y) >= lower)
                {
                    y = Math.CopySign(lower, y);
                }
            }
            else if (MaxComponent(x, y, 0) < upper)
            {
                if (preserveBasis)
                {
                    // World Z crossed with the extrusion uses only its XY direction. Unlike
                    // fill corners, these local coordinates are not re-expressed.
                    double scale = upper / MaxComponent(x, y, 0);
                    x *= scale;
                    y *= scale;
                }
                else if (Math.Abs(x) >= Math.Abs(y))
                {
                    x = Math.CopySign(upper, x);
                }
                else
                {
                    y = Math.CopySign(upper, y);
                }
            }

            stable = RenormalizeDirection(x, y, z);
            if (HasStableOcsAxis(stable.X, stable.Y, stable.Z, worldY))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStableOcsAxis(double x, double y, double z, bool worldY)
    {
        // A reader normalizes the extrusion by dividing by its length or multiplying by the
        // reciprocal, and some divide by the largest component first or use the unit direction
        // as written. Require headroom even when these calculations all happen to agree.
        double scale = MaxComponent(x, y, z);
        return scale > 0
            && HasOcsAxisMargin(x, y, worldY)
            && NormalizesWithOcsAxisMargin(x, y, z, worldY)
            && NormalizesWithOcsAxisMargin(x / scale, y / scale, z / scale, worldY);
    }

    private static bool HasConsistentOcsAxis(double x, double y, double z, bool worldY) =>
        // The direction as written must agree too: some readers use it without normalizing.
        UsesWorldYAxis(x, y) == worldY && NormalizesToOcsAxisInEveryOrder(x, y, z, worldY);

    private static bool NormalizesToOcsAxisInEveryOrder(double x, double y, double z, bool worldY)
    {
        // Every normalization order may agree on the OCS axis even without the extra margin.
        // Keeping the direction then avoids rotating the basis and moving distant vertices.
        double scale = MaxComponent(x, y, z);
        if (!(scale > 0) || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
        {
            return false;
        }

        // A reader that squares the components needs a normal norm to normalize them.
        double squared = x * x + y * y + z * z;
        if (!double.IsNormal(squared))
        {
            return false;
        }

        double length = Math.Sqrt(squared);
        double inverseLength = 1.0 / length;
        if (HasOcsAxis(x / length, y / length) != worldY
            || HasOcsAxis(x * inverseLength, y * inverseLength) != worldY)
        {
            return false;
        }

        double sx = x / scale, sy = y / scale, sz = z / scale;
        double scaledSquared = sx * sx + sy * sy + sz * sz;
        if (!double.IsNormal(scaledSquared))
        {
            return false;
        }

        double scaledLength = Math.Sqrt(scaledSquared);
        double scaledInverse = 1.0 / scaledLength;
        return HasOcsAxis(sx / scaledLength, sy / scaledLength) == worldY
            && HasOcsAxis(sx * scaledInverse, sy * scaledInverse) == worldY
            && AccuratelyNormalizesToOcsAxis(x, y, z, worldY);

        static bool HasOcsAxis(double nx, double ny) => UsesWorldYAxis(nx, ny);
    }

    private static bool AccuratelyNormalizesToOcsAxis(double x, double y, double z, bool worldY)
    {
        // More accurate multiplication or a correctly rounded norm can move a component
        // across the cutoff when every double normalization order happens to agree.
        // Normalizing first by the largest component rounds again. Instead of testing each
        // rounding order, require the exact ratio to keep a relative headroom from the cutoff.
        var (x2High, x2Low) = Square(x);
        var (y2High, y2Low) = Square(y);
        var (z2High, z2Low) = Square(z);
        var squared = Add(Add((x2High, x2Low), (y2High, y2Low)), (z2High, z2Low));
        // Compare |x| and |y| with the cutoff times the norm by squaring both sides, which
        // doubles the relative headroom. The cutoff squared, 1/4096, is an exact power of two.
        var limit = (High: squared.High / 4096, Low: squared.Low / 4096);
        var below = (High: limit.High * (1 - 2 * OcsAxisHeadroom), Low: limit.Low * (1 - 2 * OcsAxisHeadroom));
        var above = (High: limit.High * (1 + 2 * OcsAxisHeadroom), Low: limit.Low * (1 + 2 * OcsAxisHeadroom));
        return worldY
            ? Compare((x2High, x2Low), below) < 0 && Compare((y2High, y2Low), below) < 0
            : Compare((x2High, x2Low), above) > 0 || Compare((y2High, y2Low), above) > 0;

        static (double High, double Low) Square(double value)
        {
            double high = value * value;
            return (high, Math.FusedMultiplyAdd(value, value, -high));
        }

        static (double High, double Low) Add((double High, double Low) left, (double High, double Low) right)
        {
            double sum = left.High + right.High;
            double virtualRight = sum - left.High;
            double error = (left.High - (sum - virtualRight)) + (right.High - virtualRight);
            var (high, low) = TwoSum(sum, left.Low + right.Low + error);
            return (high, low);
        }

        static (double High, double Low) TwoSum(double left, double right)
        {
            double sum = left + right;
            double virtualRight = sum - left;
            return (sum, (left - (sum - virtualRight)) + (right - virtualRight));
        }

        static int Compare((double High, double Low) value, (double High, double Low) limit) =>
            value.High != limit.High ? value.High.CompareTo(limit.High) : value.Low.CompareTo(limit.Low);
    }

    private static bool NormalizesWithOcsAxisMargin(double x, double y, double z, bool worldY)
    {
        double squared = x * x + y * y + z * z;
        if (!double.IsNormal(squared))
        {
            return false;
        }

        double length = Math.Sqrt(squared);
        double inverseLength = 1.0 / length;
        return HasOcsAxisMargin(x / length, y / length, worldY)
            && HasOcsAxisMargin(x * inverseLength, y * inverseLength, worldY);
    }

    private static bool HasOcsAxisMargin(double nx, double ny, bool worldY) => worldY
        ? MaxComponent(nx, ny, 0) <= OcsAxisCutoff - OcsAxisNudge / 2
        : MaxComponent(nx, ny, 0) >= OcsAxisCutoff + OcsAxisNudge / 2;

    private static bool UsesWorldYAxis(double nx, double ny) =>
        Math.Abs(nx) < OcsAxisCutoff && Math.Abs(ny) < OcsAxisCutoff;

    private static (double X, double Y, double Z) OcsXAxis(double nx, double ny, double nz)
    {
        double x, y, z;
        if (UsesWorldYAxis(nx, ny))
        {
            x = nz; y = 0; z = -nx;
        }
        else
        {
            x = -ny; y = nx; z = 0;
        }

        double length = Math.Sqrt(x * x + y * y + z * z);
        return (x / length, y / length, z / length);
    }

    private static (double X, double Y, double Z) OcsYAxis((double X, double Y, double Z) normal,
        (double X, double Y, double Z) xAxis)
    {
        double x = normal.Y * xAxis.Z - normal.Z * xAxis.Y;
        double y = normal.Z * xAxis.X - normal.X * xAxis.Z;
        double z = normal.X * xAxis.Y - normal.Y * xAxis.X;
        double length = Math.Sqrt(x * x + y * y + z * z);
        return (x / length, y / length, z / length);
    }

    private static double ToDegrees(double radians)
    {
        double degrees = (radians % Math.Tau) * (180 / Math.PI);
        if (degrees < 0) degrees += 360;
        return degrees == 360 ? 0 : degrees;
    }

    /// <summary>Where an entity of a full drawing is written; the partial export has none and writes to model space.</summary>
    /// <param name="Owner">Handle of the block record.</param>
    /// <param name="IsPaperSpace">Whether the block is a sheet.</param>
    /// <param name="Linetype">Name of the linetype, or null for the one of the layer.</param>
    /// <param name="Reactors">Handles of the objects to notify when the entity changes, or null.</param>
    private sealed record EntityPlacement(ulong Owner, bool IsPaperSpace, string? Linetype, IReadOnlyList<ulong>? Reactors = null);

    /// <summary>A value of an entity cannot be written to DXF; the entity is skipped with this reason.</summary>
    private sealed class DxfSkipException(DwgDxfSkipReason reason, string detail) : Exception(detail)
    {
        public DwgDxfSkipReason Reason { get; } = reason;
    }

    private sealed class Groups(TextWriter writer)
    {
        public TextWriter Output { get; set; } = writer;

        /// <summary>The next unused handle.</summary>
        public ulong NextHandle { get; set; }

        /// <summary>A handle reserved for the next record, which <see cref="NewHandle"/> returns once.</summary>
        public ulong? ReservedHandle { get; set; }

        public EntityPlacement? Placement { get; set; }
        public bool EscapeSupplementaryCharacters { get; init; }

        /// <summary>The source entities by handle, for the VERTEX records of an assembled polyline or mesh.</summary>
        public required Dictionary<ulong, DwgEntity> Entities { get; init; }

        public ulong NewHandle()
        {
            if (ReservedHandle is not ulong reserved)
            {
                return NextHandle++;
            }

            ReservedHandle = null;
            return reserved;
        }

        public void Pair(int code, string value)
        {
            if (ReferenceEquals(Output, TextWriter.Null)) return;
            Output.WriteLine(code.ToString(CultureInfo.InvariantCulture));
            Output.WriteLine(value);
        }

        public void Pair(int code, int value)
        {
            if (!ReferenceEquals(Output, TextWriter.Null)) Pair(code, value.ToString(CultureInfo.InvariantCulture));
        }

        public void Pair(int code, double value)
        {
            if (!double.IsFinite(value))
            {
                throw new DxfSkipException(DwgDxfSkipReason.InvalidData, "A stored number is not finite.");
            }

            // Even the handle/validation pass must reject non-finite values, but
            // it does not need to allocate their text representation.
            if (!ReferenceEquals(Output, TextWriter.Null)) Pair(code, value.ToString("R", CultureInfo.InvariantCulture));
        }

        /// <summary>Writes complete groups that were captured before.</summary>
        public void Raw(string groups) => Output.Write(groups);

        /// <summary>Writes stored text; see <see cref="EncodeString"/>.</summary>
        public void Text(int code, string value)
        {
            if (!ReferenceEquals(Output, TextWriter.Null)) Pair(code, EncodeString(value, EscapeSupplementaryCharacters));
        }

        public void Flag(int code, bool value) => Pair(code, value ? 1 : 0);
        public void Point(int code, DwgPoint3D value) => Vector(code, value.X, value.Y, value.Z);
        public void Point(int code, DwgPoint2D value) { Pair(code, value.X); Pair(code + 10, value.Y); }
        public void Angle(int code, double radians) => Pair(code, radians * (180 / Math.PI));
        public void Handle(int code, ulong value)
        {
            if (!ReferenceEquals(Output, TextWriter.Null)) Pair(code, value.ToString("X", CultureInfo.InvariantCulture));
        }
        public void Section(string name) { Pair(0, "SECTION"); Pair(2, name); }
        public void EndSection() => Pair(0, "ENDSEC");

        public void Table(string name, string handle, int count)
        {
            Pair(0, "TABLE"); Pair(2, name); Pair(5, handle); Pair(330, "0");
            Pair(100, "AcDbSymbolTable"); Pair(70, count <= short.MaxValue ? count : 0);
        }

        public void Vector(int code, double x, double y, double z)
        {
            Pair(code, x); Pair(code + 10, y); Pair(code + 20, z);
        }
    }
}

/// <summary>Counts for a partial decoded-geometry DXF export.</summary>
/// <param name="Written">Number of entities written.</param>
/// <param name="OutsideModelSpace">Number of entities omitted because they do not belong directly to model space.</param>
/// <param name="Invalid">Number of supported model-space entities omitted for invalid geometry or unresolved/invalid layers.</param>
/// <param name="UnsupportedByKind">Counts of other model-space entities omitted, by decoded kind.</param>
public sealed record DwgDxfExportResult(int Written, int OutsideModelSpace, int Invalid,
    IReadOnlyDictionary<DwgEntityKind, int> UnsupportedByKind);
