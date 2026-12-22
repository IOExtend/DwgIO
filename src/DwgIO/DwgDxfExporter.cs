using System.Buffers;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using DwgIO.Model;

namespace DwgIO.Dxf;

/// <summary>Writes supported decoded model-space geometry to an ASCII DXF (UTF-8, AC1021).</summary>
public static class DwgDxfExporter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const string ModelRecord = "1B";
    private const string PaperRecord = "1C";
    private const string LayerTable = "10";
    private const ulong FirstLayerHandle = 0x100;
    private const int TextGroupByteLimit = 2049;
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
    /// Writes LINE, POINT, CIRCLE, ARC, LWPOLYLINE, plain 3D POLYLINE, ELLIPSE, RAY, XLINE, 3DFACE, SOLID, TRACE and TEXT in drawing units.
    /// Curve-fit and spline-fit 3D polylines are reported as unsupported.
    /// Full-turn arcs are written as circles. Near-full arcs whose DXF angles round to the same
    /// value are written as two arcs; short arcs with coincident DXF angles are counted as invalid.
    /// SOLID and TRACE corners may be re-expressed near the OCS axis cutoff. Fills without safely
    /// representable world corners are counted as invalid.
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
        bool hasText = false;
        ulong extraVertexHandles = 0;
        foreach (var entity in document.Entities)
        {
            if (entity.IsModelSpace && IsSupported(entity) && LayerName(entity, layersByHandle) is { } name)
            {
                layers.TryAdd(name, new DwgLayerInfo { Handle = 0, Name = name });
                hasText = hasText || (entity.Kind == DwgEntityKind.Text && IsValidGeometry(entity, out _));
                if (entity.Kind == DwgEntityKind.Polyline3d && entity.Geometry is { Length: >= 7 } vertices)
                {
                    extraVertexHandles += (ulong)((vertices.Length - 1) / 3);
                }
            }
        }

        using var writer = new StreamWriter(output, Utf8, bufferSize: 8192, leaveOpen: true) { NewLine = "\r\n" };
        var dxf = new Groups(writer);

        dxf.Section("HEADER");
        dxf.Pair(9, "$ACADVER"); dxf.Pair(1, "AC1021");
        dxf.Pair(9, "$HANDSEED");
        // Reserve two handles per source (split arc/ellipse or POLYLINE + SEQEND), plus 3D vertices.
        dxf.Handle(5, FirstLayerHandle + (ulong)layers.Count + 2UL * (ulong)document.Entities.Count + extraVertexHandles);
        dxf.Pair(9, "$INSUNITS");
        var units = document.HeaderVariables?.InsUnits ?? DwgInsUnits.Unitless;
        // AC1021 predates the four US survey units.
        dxf.Pair(70, units <= DwgInsUnits.Parsecs ? (int)units : 0);
        if (document.HeaderVariables is { } header)
        {
            if (header.Measurement is 0 or 1)
            {
                dxf.Pair(9, "$MEASUREMENT"); dxf.Pair(70, header.Measurement.Value);
            }

            dxf.Pair(9, "$PDMODE"); dxf.Pair(70, header.PdMode);
            if (double.IsFinite(header.PdSize))
            {
                dxf.Pair(9, "$PDSIZE"); dxf.Pair(40, header.PdSize);
            }
        }

        dxf.EndSection();
        dxf.Section("TABLES");
        WriteTables(dxf, layers.Values, hasText);
        dxf.EndSection();

        dxf.Section("BLOCKS");
        WriteSpaceBlock(dxf, ModelRecord, "*Model_Space", "1D", "1E");
        WriteSpaceBlock(dxf, PaperRecord, "*Paper_Space", "1F", "20");
        dxf.EndSection();

        // The vertex and SEQEND records folded into a written 3D polyline are part of its written sequence.
        // Only the exact records that were validated and assembled into it are consumed.
        var consumedPolyline3dChildren = new HashSet<ulong>();
        foreach (var entity in document.Entities)
        {
            if (entity.Kind == DwgEntityKind.Polyline3d && entity.Polyline3dChildHandles is { } children
                && entity.IsModelSpace && IsSupported(entity)
                && LayerName(entity, layersByHandle) is not null && IsValidGeometry(entity, out _))
            {
                consumedPolyline3dChildren.UnionWith(children);
            }
        }

        // A small feature that shares an arc endpoint limits how far adjusting the
        // extrusion may move that endpoint, even when the arc itself is much larger.
        var incidentFeatures = new IncidentFeatureIndex(CollectIncidentFeatures(document, layersByHandle));

        int written = 0;
        int outsideModelSpace = 0;
        int invalid = 0;
        var skipped = new SortedDictionary<DwgEntityKind, int>();
        ulong handle = FirstLayerHandle + (ulong)layers.Count;
        dxf.Section("ENTITIES");
        foreach (var entity in document.Entities)
        {
            if (entity.TypeCode is (0x0B or 0x06) && consumedPolyline3dChildren.Contains(entity.Handle))
            {
                continue;
            }

            if (!entity.IsModelSpace)
            {
                outsideModelSpace++;
            }
            else if (!IsSupported(entity))
            {
                skipped[entity.Kind] = skipped.GetValueOrDefault(entity.Kind) + 1;
            }
            else if (LayerName(entity, layersByHandle) is not { } layer || !IsValidGeometry(entity, out string? encodedText))
            {
                invalid++;
            }
            else
            {
                int count = WriteEntity(dxf, entity, layers[layer].Name, ref handle, encodedText, incidentFeatures);
                written += count;
                if (count == 0)
                {
                    invalid++;
                }
            }
        }

        dxf.EndSection();
        dxf.Pair(0, "EOF");
        return new DwgDxfExportResult(written, outsideModelSpace, invalid,
            new ReadOnlyDictionary<DwgEntityKind, int>(skipped));
    }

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
        if (entity.LayerName is { } explicitName)
        {
            return IsLayerName(explicitName) ? explicitName : null;
        }

        return entity.LayerHandle is ulong handle && handle != 0 ? layersByHandle.GetValueOrDefault(handle) : "0";
    }

    private static bool IsSupported(DwgEntity entity) =>
        entity.Kind is DwgEntityKind.Line or DwgEntityKind.Point or DwgEntityKind.Circle or DwgEntityKind.Arc or DwgEntityKind.Ellipse
            or DwgEntityKind.Ray or DwgEntityKind.XLine or DwgEntityKind.Face3d
        || entity is { Kind: DwgEntityKind.Text, TypeCode: 0x01 }
        || entity is { Kind: DwgEntityKind.Solid, TypeCode: 0x1F or 0x20 }
        || entity is { Kind: DwgEntityKind.Polyline3d, TypeCode: 0x10, IsPolyline3dFitted: false }
        || entity is { Kind: DwgEntityKind.Polyline, TypeCode: 0x4D }; // LWPOLYLINE, not legacy POLYLINE_2D.

    private static bool IsValidGeometry(DwgEntity entity, out string? encodedText)
    {
        encodedText = null;
        int required = entity.Kind switch
        {
            DwgEntityKind.Line or DwgEntityKind.Arc or DwgEntityKind.Ray or DwgEntityKind.XLine => 6,
            DwgEntityKind.Circle => 4,
            DwgEntityKind.Text => 9,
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

    private static bool IsValidText(DwgEntity entity, double[] geometry, out string? encodedText)
    {
        encodedText = null;
        if (entity.Text is not { Length: > 0 } text || entity.TextPlacement is not { } placement
            || !double.IsFinite(placement.Thickness) || (placement.GenerationFlags & ~6) != 0
            || geometry[3] <= 0 || geometry[5] <= 0 || Math.Abs(SignedTextSlant(geometry[6])) >= Math.PI / 2)
        {
            return false;
        }

        var decoded = DecodeUnicodeEscapes(text, out var fromEscape);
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
        if (entity.TextExtrusion is { } stored)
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

        if (h is 3 or 5)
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

    private static void WriteTables(Groups dxf, Dictionary<string, DwgLayerInfo>.ValueCollection layers, bool hasText)
    {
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
        }

        dxf.Pair(0, "ENDTAB");
        if (hasText)
        {
            dxf.Table("STYLE", "15", 1);
            dxf.Pair(0, "STYLE"); dxf.Pair(5, "16"); dxf.Pair(330, "15");
            dxf.Pair(100, "AcDbSymbolTableRecord"); dxf.Pair(100, "AcDbTextStyleTableRecord");
            dxf.Pair(2, "Standard"); dxf.Pair(70, 0); dxf.Pair(40, 0); dxf.Pair(41, 1);
            dxf.Pair(50, 0); dxf.Pair(71, 0); dxf.Pair(42, 1);
            dxf.Pair(3, "txt"); dxf.Pair(4, string.Empty);
            dxf.Pair(0, "ENDTAB");
        }

        dxf.Table("BLOCK_RECORD", "1A", 2);
        WriteSpaceRecord(dxf, ModelRecord, "*Model_Space");
        WriteSpaceRecord(dxf, PaperRecord, "*Paper_Space");
        dxf.Pair(0, "ENDTAB");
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

    private static int WriteEntity(Groups dxf, DwgEntity entity, string layer, ref ulong handle, string? encodedText,
        IncidentFeatureIndex incidentFeatures)
    {
        var kind = entity.Kind;
        if (kind == DwgEntityKind.Polyline3d)
        {
            WritePolyline3d(dxf, entity, layer, ref handle);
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
        if (kind is DwgEntityKind.Circle or DwgEntityKind.Arc && circularNormal is { } storedCircleNormal
            && !TryPlaceCircularEntity(entity, storedCircleNormal, start, end, sweep, endpointSpan,
                incidentFeatures, out circularNormal))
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
            WritePrimitive(dxf, entity, layer, handle++, kind, start, middle, circularNormal: circularNormal);
            WritePrimitive(dxf, entity, layer, handle++, kind, middle, end, circularNormal: circularNormal);
            return 2;
        }

        if (kind == DwgEntityKind.Ellipse)
        {
            var geometry = entity.Geometry!;
            start = geometry[7];
            end = geometry[8];
            var phase = ClassifyEllipsePhase(start, end);
            if (phase.Kind == EllipsePhaseKind.Full)
            {
                start = 0;
                end = Math.Tau;
            }
            else if (phase.Kind == EllipsePhaseKind.Invalid)
            {
                return 0;
            }
            else if (phase.Kind == EllipsePhaseKind.Split)
            {
                double middle = (phase.StartPhase + (Math.Tau + phase.SignedGap) / 2) % Math.Tau;
                if (middle < 0) middle += Math.Tau;
                WritePrimitive(dxf, entity, layer, handle++, kind, start, middle);
                WritePrimitive(dxf, entity, layer, handle++, kind, middle, end);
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
        if (kind == DwgEntityKind.Polyline && entity.PolylineExtrusion is { } storedNormal)
        {
            // DXF readers normalize extrusion differently. At the arbitrary-axis cutoff,
            // a rounding difference can rotate the entire polyline into another OCS basis.
            var source = RenormalizeDirection(storedNormal.X, storedNormal.Y, storedNormal.Z);
            bool worldY = UsesWorldYAxis(source.X, source.Y);
            if (!TryStabilizeOcsDirection(UnitDirection(storedNormal.X, storedNormal.Y, storedNormal.Z),
                    worldY, preserveBasis: true, out var written, out bool adjusted))
            {
                return 0;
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
                return 0;
            }

            polylineNormal = new DwgPoint3D(written.X, written.Y, written.Z);
        }

        WritePrimitive(dxf, entity, layer, handle++, kind, start, end, solid, encodedText, polylineNormal, circularNormal);
        return 1;
    }

    private static void WritePolyline3d(Groups dxf, DwgEntity entity, string layer, ref ulong handle)
    {
        var geometry = entity.Geometry!;
        ulong polylineHandle = handle++;
        BeginModelEntity(dxf, entity, layer, polylineHandle, "POLYLINE");
        dxf.Pair(100, "AcDb3dPolyline");
        dxf.Pair(66, 1); // Readers use this legacy flag to recognize the following sequence.
        dxf.Vector(10, 0, 0, 0);
        dxf.Pair(70, 8 | (int)geometry[0]);

        for (int i = 1; i < geometry.Length; i += 3)
        {
            dxf.Pair(0, "VERTEX"); dxf.Handle(5, handle++); dxf.Handle(330, polylineHandle);
            dxf.Pair(100, "AcDbEntity"); dxf.Pair(8, layer);
            dxf.Pair(100, "AcDbVertex"); dxf.Pair(100, "AcDb3dPolylineVertex");
            dxf.Vector(10, geometry[i], geometry[i + 1], geometry[i + 2]);
            dxf.Pair(70, 32);
        }

        dxf.Pair(0, "SEQEND"); dxf.Handle(5, handle++); dxf.Handle(330, polylineHandle);
        dxf.Pair(100, "AcDbEntity"); dxf.Pair(8, layer);
    }

    private static void BeginModelEntity(Groups dxf, DwgEntity entity, string layer, ulong handle, string type)
    {
        dxf.Pair(0, type); dxf.Handle(5, handle); dxf.Pair(330, ModelRecord);
        dxf.Pair(100, "AcDbEntity"); dxf.Pair(8, layer);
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
    }

    private static void WritePrimitive(Groups dxf, DwgEntity entity, string layer, ulong handle,
        DwgEntityKind kind, double start, double end, SolidPlacement? solid = null, string? encodedText = null,
        DwgPoint3D? polylineNormal = null, DwgPoint3D? circularNormal = null)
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
            DwgEntityKind.Solid => (entity.TypeCode == 0x1F ? "SOLID" : "TRACE", "AcDbTrace"),
            _ => ("ARC", "AcDbCircle"),
        };
        BeginModelEntity(dxf, entity, layer, handle, type);

        dxf.Pair(100, subclass);
        if (kind == DwgEntityKind.Text)
        {
            var placement = entity.TextPlacement!;
            if (placement.Thickness != 0)
            {
                dxf.Pair(39, placement.Thickness);
            }

            dxf.Vector(10, placement.Insert.X, placement.Insert.Y, placement.Insert.Z);
            dxf.Pair(40, geometry[3]); dxf.Pair(1, encodedText!);
            dxf.Pair(50, ToDegrees(geometry[4])); dxf.Pair(41, geometry[5]);
            dxf.Pair(51, SignedTextSlant(geometry[6]) * (180 / Math.PI)); dxf.Pair(7, "Standard");
            dxf.Pair(71, placement.GenerationFlags); dxf.Pair(72, (int)geometry[7]);
            if ((geometry[7] != 0 || geometry[8] != 0) && placement.Alignment is { } align)
            {
                dxf.Vector(11, align.X, align.Y, align.Z);
            }

            if (entity.TextExtrusion is { } textNormal)
            {
                var normal = RenormalizeDirection(textNormal.X, textNormal.Y, textNormal.Z);
                dxf.Vector(210, normal.X, normal.Y, normal.Z);
            }

            dxf.Pair(100, "AcDbText"); dxf.Pair(73, (int)geometry[8]);
            return;
        }

        if (kind == DwgEntityKind.Polyline)
        {
            dxf.Pair(90, (geometry.Length - 2) / 3);
            dxf.Pair(70, (int)geometry[0]);
            dxf.Pair(38, geometry[1]);
            for (int i = 2; i < geometry.Length; i += 3)
            {
                dxf.Pair(10, geometry[i]);
                dxf.Pair(20, geometry[i + 1]);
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

        var corners = solid?.Corners ?? geometry;
        dxf.Vector(10, corners[0], corners[1], corners[2]);
        if (kind == DwgEntityKind.Line)
        {
            dxf.Vector(11, geometry[3], geometry[4], geometry[5]);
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

    private static List<IncidentFeature> CollectIncidentFeatures(DwgDocument document,
        Dictionary<ulong, string> layersByHandle)
    {
        var features = new List<IncidentFeature>();
        foreach (var entity in document.Entities)
        {
            if (!entity.IsModelSpace || !IsSupported(entity) || LayerName(entity, layersByHandle) is null
                || entity.Kind is not (DwgEntityKind.Line or DwgEntityKind.Polyline or DwgEntityKind.Polyline3d
                    or DwgEntityKind.Face3d or DwgEntityKind.Solid or DwgEntityKind.Arc or DwgEntityKind.Ellipse)
                || entity.Geometry is not { } geometry || !IsValidGeometry(entity, out _))
            {
                continue;
            }

            switch (entity.Kind)
            {
                case DwgEntityKind.Line:
                    AddSegment(entity, (geometry[0], geometry[1], geometry[2]),
                        (geometry[3], geometry[4], geometry[5]));
                    break;
                case DwgEntityKind.Polyline:
                {
                    var basis = OcsBasis(entity.PolylineExtrusion);
                    int count = (geometry.Length - 2) / 3;
                    var first = OcsPoint(geometry[2], geometry[3], geometry[1], basis);
                    var previous = first;
                    for (int i = 1; i < count; i++)
                    {
                        var current = OcsPoint(geometry[2 + 3 * i], geometry[3 + 3 * i], geometry[1], basis);
                        AddSegment(entity, previous, current);
                        previous = current;
                    }

                    if (geometry[0] == 1 && count > 1)
                    {
                        AddSegment(entity, previous, first);
                    }

                    break;
                }
                case DwgEntityKind.Polyline3d:
                {
                    int count = (geometry.Length - 1) / 3;
                    var first = (X: geometry[1], Y: geometry[2], Z: geometry[3]);
                    var previous = first;
                    for (int i = 1; i < count; i++)
                    {
                        var current = (X: geometry[1 + 3 * i], Y: geometry[2 + 3 * i], Z: geometry[3 + 3 * i]);
                        AddSegment(entity, previous, current);
                        previous = current;
                    }

                    if (geometry[0] == 1 && count > 1)
                    {
                        AddSegment(entity, previous, first);
                    }

                    break;
                }
                case DwgEntityKind.Face3d:
                    for (int i = 0; i < 4; i++)
                    {
                        int j = (i + 1) % 4;
                        AddSegment(entity,
                            (geometry[3 * i], geometry[3 * i + 1], geometry[3 * i + 2]),
                            (geometry[3 * j], geometry[3 * j + 1], geometry[3 * j + 2]));
                    }

                    break;
                case DwgEntityKind.Solid:
                {
                    var basis = OcsBasis(entity.SolidExtrusion);
                    var points = new (double X, double Y, double Z)[4];
                    for (int i = 0; i < 4; i++)
                    {
                        points[i] = OcsPoint(geometry[3 * i], geometry[3 * i + 1], geometry[3 * i + 2], basis);
                    }

                    for (int i = 0; i < 4; i++)
                    {
                        for (int j = i + 1; j < 4; j++)
                        {
                            AddSegment(entity, points[i], points[j]);
                        }
                    }

                    break;
                }
                case DwgEntityKind.Arc:
                    AddArcEndpoints(entity, geometry, features);
                    break;
                case DwgEntityKind.Ellipse:
                    AddEllipseEndpoints(entity, geometry, features);
                    break;
            }
        }

        return features;

        void AddSegment(DwgEntity owner, (double X, double Y, double Z) a, (double X, double Y, double Z) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            double length = double.Hypot(dx, double.Hypot(dy, dz));
            if (!(length > 0) || !double.IsFinite(length))
            {
                return;
            }

            double tolerance = Math.Max(CoordinateTolerance(a.X, a.Y, a.Z),
                CoordinateTolerance(b.X, b.Y, b.Z));
            features.Add(new IncidentFeature(owner, a.X, a.Y, a.Z, b.X, b.Y, b.Z, length, tolerance));
        }
    }

    private static void AddEndpoint(DwgEntity entity, (double X, double Y, double Z) point, double length,
        List<IncidentFeature> features) =>
        features.Add(new IncidentFeature(entity, point.X, point.Y, point.Z,
            point.X, point.Y, point.Z, length, CoordinateTolerance(point.X, point.Y, point.Z)));

    private static void AddArcEndpoints(DwgEntity entity, double[] geometry, List<IncidentFeature> features)
    {
        double from = geometry[4], to = geometry[5];
        double delta = to - from;
        double remainder = (double.IsFinite(delta) ? delta : to % Math.Tau - from % Math.Tau) % Math.Tau;
        if (remainder == 0 && delta != 0 && double.IsFinite(delta))
        {
            remainder = (Math.Abs(to) >= Math.Abs(from) ? (to - delta) - from : (-from - delta) + to) % Math.Tau;
        }

        if (remainder == 0)
        {
            return; // A full-turn arc is written as a circle.
        }

        double sweep = remainder < 0 ? remainder + Math.Tau : remainder;
        var basis = OcsBasis(entity.CircularExtrusion);
        double cx = geometry[0], cy = geometry[1], cz = geometry[2], radius = geometry[3];
        var a = OcsPoint(cx + radius * Math.Cos(from), cy + radius * Math.Sin(from), cz, basis);
        var b = OcsPoint(cx + radius * Math.Cos(to), cy + radius * Math.Sin(to), cz, basis);
        double length = radius * sweep;
        if (!(length > 0) || !double.IsFinite(length))
        {
            return;
        }

        AddEndpoint(entity, a, length, features);
        AddEndpoint(entity, b, length, features);
    }

    private static void AddEllipseEndpoints(DwgEntity entity, double[] geometry, List<IncidentFeature> features)
    {
        if (ClassifyEllipsePhase(geometry[7], geometry[8]).Kind
            is EllipsePhaseKind.Full or EllipsePhaseKind.Invalid)
        {
            return; // Full ellipses have no outer endpoints; invalid ones are not written.
        }

        var normal = RenormalizeDirection(geometry[9], geometry[10], geometry[11]);
        var major = (X: geometry[3], Y: geometry[4], Z: geometry[5]);
        double ratio = geometry[6];
        double minorX = ratio * (normal.Y * major.Z - normal.Z * major.Y);
        double minorY = ratio * (normal.Z * major.X - normal.X * major.Z);
        double minorZ = ratio * (normal.X * major.Y - normal.Y * major.X);
        var a = EllipsePoint(geometry[7]);
        var b = EllipsePoint(geometry[8]);
        double length = double.Hypot(a.X - b.X, double.Hypot(a.Y - b.Y, a.Z - b.Z));
        if (!(length > 0) || !double.IsFinite(length))
        {
            return;
        }

        AddEndpoint(entity, a, length, features);
        AddEndpoint(entity, b, length, features);

        (double X, double Y, double Z) EllipsePoint(double parameter)
        {
            double c = Math.Cos(parameter), s = Math.Sin(parameter);
            return (geometry[0] + major.X * c + minorX * s, geometry[1] + major.Y * c + minorY * s,
                geometry[2] + major.Z * c + minorZ * s);
        }
    }

    private static EllipsePhase ClassifyEllipsePhase(double start, double end)
    {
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
        const double parameterTolerance = 1e-8;
        EllipsePhaseKind kind = signedGap == 0 ? EllipsePhaseKind.Full
            : signedGap > 0 && signedGap <= parameterTolerance ? EllipsePhaseKind.Invalid
            : signedGap < 0 && signedGap >= -parameterTolerance ? EllipsePhaseKind.Split
            : EllipsePhaseKind.Partial;
        return new EllipsePhase(kind, startPhase, signedGap);
    }

    private static double CoordinateTolerance(double x, double y, double z)
    {
        double scale = MaxComponent(x, y, z);
        if (!(scale > 0) || !double.IsFinite(scale))
        {
            return 0;
        }

        return Math.ScaleB(8, Math.ILogB(scale) - 52);
    }

    private static ((double X, double Y, double Z) Normal, (double X, double Y, double Z) XAxis,
        (double X, double Y, double Z) YAxis) OcsBasis(DwgPoint3D? extrusion)
    {
        (double X, double Y, double Z) normal = extrusion is { } value
            ? RenormalizeDirection(value.X, value.Y, value.Z)
            : (0, 0, 1);
        var xAxis = OcsXAxis(normal.X, normal.Y, normal.Z);
        var yAxis = OcsYAxis(normal, xAxis);
        return (normal, xAxis, yAxis);
    }

    private static (double X, double Y, double Z) OcsPoint(double x, double y, double z,
        ((double X, double Y, double Z) Normal, (double X, double Y, double Z) XAxis,
            (double X, double Y, double Z) YAxis) basis) =>
        WorldPoint(x, y, z, basis.XAxis, basis.YAxis, basis.Normal);

    private static bool TryPlaceCircularEntity(DwgEntity entity, DwgPoint3D stored,
        double start, double end, double sweep, double endpointSpan,
        IncidentFeatureIndex incidentFeatures, out DwgPoint3D? normal)
    {
        var geometry = entity.Geometry!;
        normal = stored;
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
            double startLimit = endpointLimit, endLimit = endpointLimit;
            if (incidentFeatures.Count > 0)
            {
                // A short adjoining feature at either outer join limits how far that
                // endpoint may move when the extrusion is adjusted.
                var startPoint = WorldPoint(x + radius * Math.Cos(geometry[4]),
                    y + radius * Math.Sin(geometry[4]), z, sourceX, sourceY, source);
                var endPoint = WorldPoint(x + radius * Math.Cos(geometry[5]),
                    y + radius * Math.Sin(geometry[5]), z, sourceX, sourceY, source);
                double startIncident = incidentFeatures.ShortestLength(startPoint, entity);
                double endIncident = incidentFeatures.ShortestLength(endPoint, entity);
                if (double.IsFinite(startIncident))
                {
                    startLimit = Math.Min(startLimit, OcsDisplacementRatio * startIncident);
                }

                if (double.IsFinite(endIncident))
                {
                    endLimit = Math.Min(endLimit, OcsDisplacementRatio * endIncident);
                }
            }

            if (!EndpointWithinLimit(geometry[4], start, startLimit)
                || !EndpointWithinLimit(geometry[5], end, endLimit))
            {
                return false;
            }
        }

        normal = new DwgPoint3D(written.X, written.Y, written.Z);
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

    private enum EllipsePhaseKind
    {
        Full,
        Invalid,
        Split,
        Partial,
    }

    private readonly record struct EllipsePhase(EllipsePhaseKind Kind, double StartPhase, double SignedGap);

    private readonly record struct IncidentFeature(
        DwgEntity Owner,
        double StartX, double StartY, double StartZ,
        double EndX, double EndY, double EndZ,
        double Length,
        double Tolerance);

    private sealed class IncidentFeatureIndex(IReadOnlyList<IncidentFeature> features)
    {
        private const int LeafSize = 8;
        private IncidentFeature[]? items;
        private Node? root;

        public int Count => features.Count;

        public double ShortestLength((double X, double Y, double Z) point, DwgEntity owner)
        {
            if (features.Count == 0)
            {
                return double.PositiveInfinity;
            }

            var currentItems = items;
            var currentRoot = root;
            if (currentItems is null || currentRoot is null)
            {
                currentItems = features.ToArray();
                items = currentItems;
                currentRoot = Build(currentItems, 0, currentItems.Length);
                root = currentRoot;
            }

            double tolerance = CoordinateTolerance(point.X, point.Y, point.Z);
            double shortest = double.PositiveInfinity;
            Search(currentRoot, currentItems, point.X, point.Y, point.Z, tolerance, owner, ref shortest);
            return shortest;
        }

        private static double Center(double start, double end) => start * 0.5 + end * 0.5;

        private static Node Build(IncidentFeature[] items, int start, int count)
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            double centerMinX = double.PositiveInfinity, centerMinY = double.PositiveInfinity,
                centerMinZ = double.PositiveInfinity;
            double centerMaxX = double.NegativeInfinity, centerMaxY = double.NegativeInfinity,
                centerMaxZ = double.NegativeInfinity;
            double maxTolerance = 0;
            int end = start + count;
            for (int i = start; i < end; i++)
            {
                var feature = items[i];
                minX = Math.Min(minX, Math.Min(feature.StartX, feature.EndX));
                minY = Math.Min(minY, Math.Min(feature.StartY, feature.EndY));
                minZ = Math.Min(minZ, Math.Min(feature.StartZ, feature.EndZ));
                maxX = Math.Max(maxX, Math.Max(feature.StartX, feature.EndX));
                maxY = Math.Max(maxY, Math.Max(feature.StartY, feature.EndY));
                maxZ = Math.Max(maxZ, Math.Max(feature.StartZ, feature.EndZ));
                double centerX = Center(feature.StartX, feature.EndX);
                double centerY = Center(feature.StartY, feature.EndY);
                double centerZ = Center(feature.StartZ, feature.EndZ);
                centerMinX = Math.Min(centerMinX, centerX);
                centerMinY = Math.Min(centerMinY, centerY);
                centerMinZ = Math.Min(centerMinZ, centerZ);
                centerMaxX = Math.Max(centerMaxX, centerX);
                centerMaxY = Math.Max(centerMaxY, centerY);
                centerMaxZ = Math.Max(centerMaxZ, centerZ);
                maxTolerance = Math.Max(maxTolerance, feature.Tolerance);
            }

            if (count <= LeafSize)
            {
                return new Node(minX, minY, minZ, maxX, maxY, maxZ, maxTolerance, start, count, null, null);
            }

            double spanX = centerMaxX - centerMinX;
            double spanY = centerMaxY - centerMinY;
            double spanZ = centerMaxZ - centerMinZ;
            int axis = spanX >= spanY && spanX >= spanZ ? 0 : spanY >= spanZ ? 1 : 2;
            int mid = start + count / 2;
            Select(items, start, end, mid, axis);
            Node left = Build(items, start, mid - start);
            Node right = Build(items, mid, end - mid);
            return new Node(minX, minY, minZ, maxX, maxY, maxZ, maxTolerance, start, count, left, right);
        }

        private static void Select(IncidentFeature[] items, int start, int end, int index, int axis)
        {
            // Narrow the range around the median without sorting both partitions.
            while (end - start > 1)
            {
                int middle = start + (end - start) / 2;
                double first = CenterOn(items[start], axis);
                double second = CenterOn(items[middle], axis);
                double third = CenterOn(items[end - 1], axis);
                double pivot = first < second
                    ? second < third ? second : first < third ? third : first
                    : first < third ? first : second < third ? third : second;
                int i = start, j = end - 1;
                while (i <= j)
                {
                    while (i < end && CenterOn(items[i], axis) < pivot)
                    {
                        i++;
                    }

                    while (j >= start && CenterOn(items[j], axis) > pivot)
                    {
                        j--;
                    }

                    if (i <= j)
                    {
                        (items[i], items[j]) = (items[j], items[i]);
                        i++;
                        j--;
                    }
                }

                if (index <= j)
                {
                    end = j + 1;
                }
                else if (index >= i)
                {
                    start = i;
                }
                else
                {
                    return;
                }
            }
        }

        private static double CenterOn(in IncidentFeature feature, int axis) => axis switch
        {
            0 => Center(feature.StartX, feature.EndX),
            1 => Center(feature.StartY, feature.EndY),
            _ => Center(feature.StartZ, feature.EndZ),
        };

        private static void Search(Node node, IncidentFeature[] items, double x, double y, double z,
            double tolerance, DwgEntity owner, ref double shortest)
        {
            double dx = x < node.MinX ? node.MinX - x : x > node.MaxX ? x - node.MaxX : 0;
            double dy = y < node.MinY ? node.MinY - y : y > node.MaxY ? y - node.MaxY : 0;
            double dz = z < node.MinZ ? node.MinZ - z : z > node.MaxZ ? z - node.MaxZ : 0;
            if (double.Hypot(dx, double.Hypot(dy, dz)) > Math.Max(tolerance, node.MaxTolerance))
            {
                return;
            }

            if (node.Left is null || node.Right is null)
            {
                int end = node.Start + node.Count;
                for (int i = node.Start; i < end; i++)
                {
                    var feature = items[i];
                    if (ReferenceEquals(feature.Owner, owner))
                    {
                        continue;
                    }

                    if (DistanceToSegment(feature, x, y, z) <= Math.Max(tolerance, feature.Tolerance))
                    {
                        shortest = Math.Min(shortest, feature.Length);
                    }
                }

                return;
            }

            Search(node.Left, items, x, y, z, tolerance, owner, ref shortest);
            Search(node.Right, items, x, y, z, tolerance, owner, ref shortest);
        }

        private static double DistanceToSegment(in IncidentFeature feature, double x, double y, double z)
        {
            double dx = feature.EndX - feature.StartX;
            double dy = feature.EndY - feature.StartY;
            double dz = feature.EndZ - feature.StartZ;
            double length = double.Hypot(dx, double.Hypot(dy, dz));
            double wx = x - feature.StartX;
            double wy = y - feature.StartY;
            double wz = z - feature.StartZ;
            if (length > 0 && double.IsFinite(length))
            {
                double ux = dx / length, uy = dy / length, uz = dz / length;
                double projection = wx * ux + wy * uy + wz * uz;
                if (projection > 0)
                {
                    if (projection >= length)
                    {
                        wx -= dx;
                        wy -= dy;
                        wz -= dz;
                    }
                    else
                    {
                        wx -= ux * projection;
                        wy -= uy * projection;
                        wz -= uz * projection;
                    }
                }
            }

            return double.Hypot(wx, double.Hypot(wy, wz));
        }

        private sealed class Node(double minX, double minY, double minZ, double maxX, double maxY, double maxZ,
            double maxTolerance, int start, int count, Node? left, Node? right)
        {
            public double MinX { get; } = minX;
            public double MinY { get; } = minY;
            public double MinZ { get; } = minZ;
            public double MaxX { get; } = maxX;
            public double MaxY { get; } = maxY;
            public double MaxZ { get; } = maxZ;
            public double MaxTolerance { get; } = maxTolerance;
            public int Start { get; } = start;
            public int Count { get; } = count;
            public Node? Left { get; } = left;
            public Node? Right { get; } = right;
        }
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

    private sealed class Groups(TextWriter writer)
    {
        public void Pair(int code, string value)
        {
            writer.WriteLine(code.ToString(CultureInfo.InvariantCulture));
            writer.WriteLine(value);
        }

        public void Pair(int code, int value) => Pair(code, value.ToString(CultureInfo.InvariantCulture));
        public void Pair(int code, double value) => Pair(code, value.ToString("R", CultureInfo.InvariantCulture));
        public void Handle(int code, ulong value) => Pair(code, value.ToString("X", CultureInfo.InvariantCulture));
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
