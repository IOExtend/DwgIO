using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

/// <summary>Writes a parsed <see cref="DwgDocument"/> to JSON.</summary>
public static partial class DwgJsonExporter
{
    private const int FlushThreshold = 64 * 1024;

    /// <summary>Writes <paramref name="document"/> as JSON to <paramref name="output"/>.</summary>
    public static void Write(DwgDocument document, Stream output, DwgJsonExportOptions options)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions
        {
            Indented = options.Indented,
        });

        writer.WriteStartObject();

        writer.WriteStartObject("file");
        writer.WriteString("path", document.Path);
        writer.WriteNumber("size", document.FileSize);
        writer.WriteEndObject();

        writer.WriteStartObject("version");
        writer.WriteString("magic", document.Version.Magic);
        writer.WriteString("release", document.Version.Release);
        writer.WriteNumber("year", document.Version.Year);
        writer.WriteString("family", document.Version.Family.ToString());
        writer.WriteEndObject();

        if (document.ContainerHeader is { } header)
        {
            writer.WriteStartObject("containerHeader");
            writer.WriteNumber("maintenanceVersion", header.FileHeader.MaintenanceVersion);
            writer.WriteString("codepage", header.FileHeader.CodepageName);
            writer.WriteNumber("securityFlags", header.SecurityFlags);
            writer.WriteNumber("summaryInfoOffset", header.SummaryInfoOffset);
            writer.WriteNumber("vbaProjectOffset", header.VbaProjectOffset);
            writer.WriteString("fileId", header.FileId);
            writer.WriteNumber("lastPageNumber", header.LastPageNumber);
            writer.WriteNumber("gapCount", header.GapCount);
            writer.WriteNumber("pageCount", header.PageCount);
            writer.WriteNumber("pageMapPageNumber", header.PageMapPageNumber);
            writer.WriteNumber("pageMapOffset", header.PageMapOffset);
            writer.WriteNumber("sectionMapPageNumber", header.SectionMapPageNumber);
            writer.WriteNumber("pageTableLength", header.PageTableLength);
            writer.WriteNumber("gapTableLength", header.GapTableLength);
            writer.WriteBoolean("crc32Valid", header.HeaderCrcValid);
            writer.WriteEndObject();
        }

        if (document.SummaryInfo is { } summary)
        {
            writer.WriteStartObject("summaryInfo");
            writer.WriteString("title", summary.Title);
            writer.WriteString("subject", summary.Subject);
            writer.WriteString("author", summary.Author);
            writer.WriteString("keywords", summary.Keywords);
            writer.WriteString("comments", summary.Comments);
            writer.WriteString("lastSavedBy", summary.LastSavedBy);
            writer.WriteString("revisionNumber", summary.RevisionNumber);
            writer.WriteString("hyperlinkBase", summary.HyperlinkBase);
            writer.WriteString("createdUtc", summary.CreatedUtc?.ToString("O"));
            writer.WriteString("modifiedUtc", summary.ModifiedUtc?.ToString("O"));
            writer.WriteStartArray("customProperties");
            foreach (var property in summary.Properties)
            {
                writer.WriteStartObject();
                writer.WriteString("key", property.Key);
                writer.WriteString("value", property.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteNumber("pageCount", document.PageCount ?? 0);

        if (document.AppInfo is { } appInfo)
        {
            writer.WriteStartObject("appInfo");
            writer.WriteString("name", appInfo.Name);
            writer.WriteString("version", appInfo.Version);
            writer.WriteString("comment", appInfo.Comment);
            writer.WriteString("product", appInfo.Product);
            writer.WriteString("productXml", appInfo.ProductXml);
            writer.WriteEndObject();
        }

        if (!document.AppInfoHistory.IsEmpty)
        {
            writer.WriteStartObject("appInfoHistory");
            writer.WriteNumber("size", document.AppInfoHistory.Length);
            if (document.AppInfoHistoryInfo is { } history)
            {
                writer.WriteNumber("entryCount", history.EntryCount);
                if (history.RecordedVersion is not null)
                {
                    writer.WriteString("recordedVersion", history.RecordedVersion);
                }
            }
            writer.WriteEndObject();
        }

        if (document.RevHistory is { } revHistory)
        {
            writer.WriteStartObject("revHistory");
            writer.WriteNumber("classVersion", revHistory.ClassVersion);
            writer.WriteNumber("classMinor", revHistory.ClassMinor);
            writer.WriteStartArray("histories");
            foreach (uint history in revHistory.Histories)
            {
                writer.WriteNumberValue(history);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (document.AuxHeader is { } auxHeader)
        {
            writer.WriteStartObject("auxHeader");
            writer.WriteNumber("dwgVersion", auxHeader.DwgVersion);
            writer.WriteNumber("maintVersion", auxHeader.MaintVersion);
            writer.WriteNumber("numsaves", auxHeader.Numsaves);
            writer.WriteString("createdUtc", auxHeader.CreatedUtc?.ToString("O"));
            writer.WriteString("modifiedUtc", auxHeader.ModifiedUtc?.ToString("O"));
            writer.WriteNumber("handseed", auxHeader.Handseed);
            writer.WriteEndObject();
        }

        if (document.Template is { } template)
        {
            writer.WriteStartObject("template");
            writer.WriteString("description", template.Description);
            writer.WriteNumber("measurement", template.Measurement);
            writer.WriteEndObject();
        }

        if (document.HeaderVariables is { } headerVariables)
        {
            writer.WriteStartObject("headerVariables");
            writer.WriteString("insUnits", headerVariables.InsUnits.ToString());
            writer.WriteNumber("insUnitsCode", (ushort)headerVariables.InsUnits);
            if (headerVariables.Measurement is int measurement)
            {
                writer.WriteNumber("measurement", measurement);
            }

            writer.WriteNumber("lUnits", headerVariables.LUnits);
            writer.WriteNumber("lUprec", headerVariables.LUprec);
            writer.WriteNumber("aUnits", headerVariables.AUnits);
            writer.WriteNumber("aUprec", headerVariables.AUprec);
            if (headerVariables.AngDir) writer.WriteBoolean("angDir", true);
            if (headerVariables.MirrText) writer.WriteBoolean("mirrText", true);
            if (headerVariables.PlineGen) writer.WriteBoolean("plineGen", true);
            if (headerVariables.OrthoMode) writer.WriteBoolean("orthoMode", true);
            if (headerVariables.FillMode) writer.WriteBoolean("fillMode", true);
            if (headerVariables.QTextMode) writer.WriteBoolean("qTextMode", true);
            if (headerVariables.PsLtScale) writer.WriteBoolean("psLtScale", true);
            writer.WriteNumber("pdMode", headerVariables.PdMode);
            // Header doubles are stored as raw bits, so NaN or infinity, which JSON cannot hold, is written as null.
            int nonFiniteHeaderValues = 0;
            nonFiniteHeaderValues += WriteNumberOrNull(writer, "pdSize", headerVariables.PdSize);
            nonFiniteHeaderValues += WriteNumberOrNull(writer, "ltScale", headerVariables.LtScale);
            nonFiniteHeaderValues += WriteNumberOrNull(writer, "textSize", headerVariables.TextSize);
            if (headerVariables.TraceWid is double traceWid)
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "traceWid", traceWid);
            if (headerVariables.SketchInc is double sketchInc)
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "sketchInc", sketchInc);
            if (headerVariables.FilletRad is double filletRad)
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "filletRad", filletRad);
            if (headerVariables.ChamferA is double chamferA)
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "chamferA", chamferA);
            if (headerVariables.ChamferB is double chamferB)
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "chamferB", chamferB);
            if (headerVariables.ChamferC is double chamferC)
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "chamferC", chamferC);
            if (headerVariables.Thickness != 0)
            {
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "thickness", headerVariables.Thickness);
            }

            if (headerVariables.PlineWid != 0)
            {
                nonFiniteHeaderValues += WriteNumberOrNull(writer, "plineWid", headerVariables.PlineWid);
            }

            nonFiniteHeaderValues += WriteNumberOrNull(writer, "ceLtScale", headerVariables.CeLtScale);
            nonFiniteHeaderValues += WriteNumberOrNull(writer, "dimScale", headerVariables.DimScale);
            writer.WriteNumber("ceColorIndex", headerVariables.CeColorIndex);
            if (headerVariables.CeTrueColorRgb is { } ceTrueColor)
            {
                writer.WriteString("ceTrueColorRgb", $"#{ceTrueColor:X6}");
            }

            writer.WriteNumber("ceLWeight", headerVariables.CeLWeight);
            nonFiniteHeaderValues += WritePoint3D(writer, "insBase", headerVariables.InsBase);
            nonFiniteHeaderValues += WritePoint3D(writer, "extMin", headerVariables.ExtMin);
            nonFiniteHeaderValues += WritePoint3D(writer, "extMax", headerVariables.ExtMax);
            nonFiniteHeaderValues += WritePoint2D(writer, "limMin", headerVariables.LimMin);
            nonFiniteHeaderValues += WritePoint2D(writer, "limMax", headerVariables.LimMax);
            if (headerVariables.LimCheck)
            {
                writer.WriteBoolean("limCheck", true);
            }

            nonFiniteHeaderValues += WritePoint3D(writer, "pInsBase", headerVariables.PInsBase);
            nonFiniteHeaderValues += WritePoint3D(writer, "pExtMin", headerVariables.PExtMin);
            nonFiniteHeaderValues += WritePoint3D(writer, "pExtMax", headerVariables.PExtMax);
            nonFiniteHeaderValues += WritePoint2D(writer, "pLimMin", headerVariables.PLimMin);
            nonFiniteHeaderValues += WritePoint2D(writer, "pLimMax", headerVariables.PLimMax);
            if (headerVariables.PLimCheck)
            {
                writer.WriteBoolean("pLimCheck", true);
            }

            writer.WriteString("createdUtc", headerVariables.CreatedUtc?.ToString("O"));
            writer.WriteString("modifiedUtc", headerVariables.ModifiedUtc?.ToString("O"));
            writer.WriteNumber("handseed", headerVariables.Handseed);
            writer.WriteString("menuName", headerVariables.MenuName);
            writer.WriteString("fingerprintGuid", headerVariables.FingerprintGuid);
            writer.WriteString("versionGuid", headerVariables.VersionGuid);
            writer.WriteString("hyperlinkBase", headerVariables.HyperlinkBase);
            WriteHeaderHandles(writer, headerVariables.Handles);
            // The map repeats the typed values above, so its count already includes theirs.
            nonFiniteHeaderValues = Math.Max(nonFiniteHeaderValues,
                WriteHeaderVariableMap(writer, headerVariables.Variables));
            if (nonFiniteHeaderValues > 0)
            {
                options.ReportDiagnostic?.Invoke(
                    $"headerVariables: {nonFiniteHeaderValues} non-finite value(s) written as null");
            }

            writer.WriteEndObject();
        }

        if (document.Preview is { } preview)
        {
            writer.WriteStartObject("preview");
            writer.WriteString("imageKind", preview.ImageKind.ToString());
            writer.WriteNumber("imageSize", preview.ImageBytes.Length);
            writer.WriteEndObject();
        }

        if (document.FileDepList is { } deps)
        {
            writer.WriteStartObject("fileDepList");
            writer.WriteStartArray("features");
            foreach (var feature in deps.Features)
            {
                writer.WriteStringValue(feature);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("files");
            foreach (var file in deps.Files)
            {
                writer.WriteStartObject();
                writer.WriteString("filename", file.Filename);
                writer.WriteString("foundPath", file.FoundPath);
                writer.WriteNumber("fileSize", file.FileSize);
                writer.WriteBoolean("affectsGraphics", file.AffectsGraphics);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteStartObject("objects");
        writer.WriteNumber("count", document.Objects.Count);
        writer.WriteNumber("handleMapEntries", document.HandleMap?.Count ?? 0);
        writer.WriteStartObject("byType");
        var typesByCode = document.Objects.GroupBy(o => o.TypeCode).OrderByDescending(g => g.Count()).ToArray();
        foreach (var group in typesByCode)
        {
            writer.WriteNumber(group.Key.ToString("X", System.Globalization.CultureInfo.InvariantCulture), group.Count());
        }

        writer.WriteEndObject();
        writer.WriteStartObject("byTypeName");
        // Grouped by name, as inspect counts them: a class can share its name with a fixed type.
        foreach (var group in document.Objects.GroupBy(o => o.TypeName).OrderByDescending(g => g.Count()))
        {
            writer.WriteNumber(group.Key, group.Count());
        }

        writer.WriteEndObject();
        writer.WriteEndObject();

        if (document.Classes.Count > 0)
        {
            writer.WriteStartArray("classes");
            foreach (var cls in document.Classes)
            {
                writer.WriteStartObject();
                writer.WriteNumber("classNumber", cls.ClassNumber);
                writer.WriteNumber("proxyFlags", cls.ProxyFlags);
                writer.WriteString("appName", cls.AppName);
                writer.WriteString("cppClassName", cls.CppClassName);
                writer.WriteString("dxfName", cls.DxfName);
                writer.WriteBoolean("wasZombie", cls.WasZombie);
                writer.WriteNumber("itemClassId", cls.ItemClassId);
                writer.WriteBoolean("isEntity", cls.IsEntity);
                writer.WriteNumber("instanceCount", cls.InstanceCount);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (document.Layers.Count > 0)
        {
            writer.WriteStartArray("layers");
            foreach (var layer in document.Layers)
            {
                writer.WriteStartObject();
                writer.WriteString("handle", layer.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
                writer.WriteString("name", layer.Name);
                writer.WriteNumber("colorIndex", layer.ColorIndex);
                if (layer.TrueColorRgb is { } layerTrueColor)
                {
                    writer.WriteString("trueColorRgb", $"#{layerTrueColor:X6}");
                }

                writer.WriteBoolean("isOn", layer.IsOn);
                writer.WriteBoolean("isFrozen", layer.IsFrozen);
                writer.WriteBoolean("isLocked", layer.IsLocked);
                writer.WriteBoolean("isPlottable", layer.IsPlottable);
                writer.WriteNumber("lineWeight", layer.LineWeight);
                writer.WriteEndObject();
                FlushWhenReady(writer);
            }

            writer.WriteEndArray();
        }

        writer.WriteNumber("entityCount", document.Entities.Count);
        writer.WriteStartArray("entities");
        foreach (var entity in document.Entities)
        {
            writer.WriteStartObject();
            writer.WriteString("type", entity.TypeName);
            writer.WriteString("handle", entity.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("kind", entity.Kind.ToString());
            if (entity.Geometry is { } geometry)
            {
                writer.WriteStartArray("geometry");
                int nonFiniteValues = 0;
                foreach (var value in geometry)
                {
                    if (double.IsFinite(value))
                    {
                        writer.WriteNumberValue(Math.Round(value, 6));
                    }
                    else
                    {
                        writer.WriteNullValue();
                        nonFiniteValues++;
                    }
                    FlushWhenReady(writer);
                }

                writer.WriteEndArray();
                if (nonFiniteValues > 0)
                {
                    options.ReportDiagnostic?.Invoke(
                        $"entity {entity.Handle:X}: {nonFiniteValues} non-finite geometry value(s) written as null");
                }
            }

            if (entity.Kind == DwgEntityKind.Polyline)
            {
                if (entity.PolylineExtrusion is { } polylineNormal && polylineNormal != new DwgPoint3D(0, 0, 1)
                    && double.IsFinite(polylineNormal.X) && double.IsFinite(polylineNormal.Y) && double.IsFinite(polylineNormal.Z))
                {
                    WritePoint3D(writer, "polylineExtrusion", polylineNormal);
                }

                if (entity.PolylineThickness != 0 && double.IsFinite(entity.PolylineThickness))
                {
                    writer.WriteNumber("polylineThickness", entity.PolylineThickness);
                }

                if (entity.PolylineConstantWidth != 0 && double.IsFinite(entity.PolylineConstantWidth))
                {
                    writer.WriteNumber("polylineConstantWidth", entity.PolylineConstantWidth);
                }

                if (entity.LwPolylineLinetypeGeneration)
                {
                    writer.WriteBoolean("lwPolylineLinetypeGeneration", true);
                }

                // Closure is already carried in the geometry; only extra header flags need a JSON member.
                if (entity.Polyline2dFlags is uint flags && (flags & ~1u) != 0)
                {
                    writer.WriteNumber("polyline2dFlags", flags);
                }

                if (entity.Polyline2dCurveType is uint curveType && curveType != 0)
                {
                    writer.WriteNumber("polyline2dCurveType", curveType);
                }

                if (entity.Polyline2dVertexFlags is { } vertexFlags && entity.Geometry is { Length: >= 2 } flagGeometry
                    && (flagGeometry.Length - 2) % 3 == 0 && vertexFlags.Count == (flagGeometry.Length - 2) / 3
                    && vertexFlags.Any(f => f != 0))
                {
                    writer.WriteStartArray("polyline2dVertexFlags");
                    foreach (byte flag in vertexFlags)
                    {
                        writer.WriteNumberValue(flag);
                        FlushWhenReady(writer);
                    }
                    writer.WriteEndArray();
                }

                if (entity.PolylineDefaultWidths is { } defaults &&
                    double.IsFinite(defaults.X) && double.IsFinite(defaults.Y))
                {
                    writer.WriteStartObject("polylineDefaultWidths");
                    writer.WriteNumber("start", defaults.X);
                    writer.WriteNumber("end", defaults.Y);
                    writer.WriteEndObject();
                }

                if (entity.PolylineVertexWidths is { } widths && entity.Geometry is { Length: >= 2 } polyline
                    && (polyline.Length - 2) % 3 == 0 && widths.Count == (polyline.Length - 2) / 3
                    && widths.All(w => double.IsFinite(w.X) && double.IsFinite(w.Y)))
                {
                    writer.WriteStartArray("polylineVertexWidths");
                    foreach (var width in widths)
                    {
                        writer.WriteStartObject();
                        writer.WriteNumber("start", width.X);
                        writer.WriteNumber("end", width.Y);
                        writer.WriteEndObject();
                        FlushWhenReady(writer);
                    }
                    writer.WriteEndArray();
                }
            }

            if (entity.LinePointExtrusion is { } linePointNormal
                && double.IsFinite(linePointNormal.X) && double.IsFinite(linePointNormal.Y) && double.IsFinite(linePointNormal.Z))
            {
                WritePoint3D(writer, "linePointExtrusion", linePointNormal);
            }

            if (entity.LinePointThickness != 0 && double.IsFinite(entity.LinePointThickness))
            {
                writer.WriteNumber("linePointThickness", entity.LinePointThickness);
            }

            if (entity.Kind == DwgEntityKind.Point && entity.PointRotation != 0 && double.IsFinite(entity.PointRotation))
            {
                writer.WriteNumber("pointRotation", entity.PointRotation);
            }

            if (entity.CircularExtrusion is { } normal
                && double.IsFinite(normal.X) && double.IsFinite(normal.Y) && double.IsFinite(normal.Z))
            {
                WritePoint3D(writer, "circularExtrusion", normal);
            }

            if (entity.CircularThickness != 0 && double.IsFinite(entity.CircularThickness))
            {
                writer.WriteNumber("circularThickness", entity.CircularThickness);
            }

            if (entity.SolidExtrusion is { } solidNormal
                && double.IsFinite(solidNormal.X) && double.IsFinite(solidNormal.Y) && double.IsFinite(solidNormal.Z))
            {
                WritePoint3D(writer, "solidExtrusion", solidNormal);
            }

            if (entity.TextExtrusion is { } textNormal
                && double.IsFinite(textNormal.X) && double.IsFinite(textNormal.Y) && double.IsFinite(textNormal.Z))
            {
                WritePoint3D(writer, "textExtrusion", textNormal);
            }

            // Geometry holds only one anchor, so justified text also writes both stored points.
            if (entity.TextAlignmentPoint is { } textAlignment && entity.TextInsertionPoint is { } textInsertion)
            {
                WritePoint3D(writer, "textInsertionPoint", textInsertion);
                WritePoint3D(writer, "textAlignmentPoint", textAlignment);
            }

            if (entity.MTextExtrusion is { } mtextNormal
                && double.IsFinite(mtextNormal.X) && double.IsFinite(mtextNormal.Y) && double.IsFinite(mtextNormal.Z))
            {
                WritePoint3D(writer, "mtextExtrusion", mtextNormal);
            }

            if (entity.MTextXAxis is { } mtextXAxis
                && double.IsFinite(mtextXAxis.X) && double.IsFinite(mtextXAxis.Y) && double.IsFinite(mtextXAxis.Z))
            {
                WritePoint3D(writer, "mtextXAxis", mtextXAxis);
            }

            if (entity.Kind == DwgEntityKind.MText && entity.MTextLayout is { } layout)
            {
                writer.WriteStartObject("mtextLayout");
                writer.WriteNumber("drawingDirection", layout.DrawingDirection);
                writer.WriteNumber("lineSpacingStyle", layout.LineSpacingStyle);
                if (double.IsFinite(layout.LineSpacingFactor))
                {
                    writer.WriteNumber("lineSpacingFactor", layout.LineSpacingFactor);
                }
                writer.WriteEndObject();
            }

            if (entity.Kind == DwgEntityKind.Face3d && entity.FaceInvisibleEdges != 0)
            {
                writer.WriteNumber("faceInvisibleEdges", entity.FaceInvisibleEdges);
            }

            if (entity.LineTypeScale > 0 && entity.LineTypeScale != 1 && double.IsFinite(entity.LineTypeScale))
            {
                writer.WriteNumber("lineTypeScale", entity.LineTypeScale);
            }

            if (entity.LineWeight is short lineWeight)
            {
                writer.WriteNumber("lineWeight", lineWeight);
            }

            if (entity.IsInvisible)
            {
                writer.WriteBoolean("isInvisible", true);
            }

            // Written always: 0 (BYBLOCK) and 256 (BYLAYER) must be distinguishable.
            writer.WriteNumber("colorIndex", entity.ColorIndex);
            if (entity.TrueColorRgb is { } trueColor)
            {
                writer.WriteString("trueColorRgb", $"#{trueColor:X6}");
            }

            if (entity.ColorBookHandle is { } bookColorHandle)
            {
                writer.WriteString("colorBookHandle", bookColorHandle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            }

            if (entity.LayerName is { } layerName)
            {
                writer.WriteString("layer", layerName);
            }

            if (entity.LayerHandle is { } layerHandle)
            {
                writer.WriteString("layerHandle", layerHandle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            }

            if (entity.ColorIndex == 256 && entity.LayerColorIndex is int resolvedColor)
            {
                writer.WriteNumber("effectiveColorIndex", resolvedColor);
            }

            if (entity.Text is { } rawText)
            {
                writer.WriteString("text", rawText);
                if (entity.PlainText is { } plainText && plainText != rawText)
                {
                    writer.WriteString("plainText", plainText);
                }
            }

            if (entity.Attrib is { } attrib)
            {
                writer.WriteStartObject("attrib");
                writer.WriteString("tag", attrib.Tag);
                if (!string.IsNullOrEmpty(attrib.Prompt))
                {
                    writer.WriteString("prompt", attrib.Prompt);
                }

                writer.WriteNumber("flags", attrib.Flags);
                writer.WriteEndObject();
            }

            if (entity.Kind == DwgEntityKind.Insert)
            {
                WriteBlockReference(writer, entity);
            }

            if (entity.Dimension is { } dim)
            {
                writer.WriteStartObject("dimension");
                if (!string.IsNullOrEmpty(dim.UserText))
                {
                    writer.WriteString("userText", dim.UserText);
                }

                writer.WriteNumber("actualMeasurement", double.IsFinite(dim.ActualMeasurement) ? Math.Round(dim.ActualMeasurement, 6) : 0);
                writer.WriteStartArray("textMidPoint");
                WriteFiniteNumber(writer, dim.TextMidPoint.X);
                WriteFiniteNumber(writer, dim.TextMidPoint.Y);
                writer.WriteEndArray();
                writer.WriteStartArray("definitionPoint");
                WriteFiniteNumber(writer, dim.DefinitionPoint.X);
                WriteFiniteNumber(writer, dim.DefinitionPoint.Y);
                WriteFiniteNumber(writer, dim.DefinitionPoint.Z);
                writer.WriteEndArray();
                writer.WriteNumber("flags", dim.Flags);
                writer.WriteEndObject();
            }

            if (entity.Hatch is { } hatch)
            {
                writer.WriteStartObject("hatch");
                writer.WriteString("patternName", hatch.PatternName);
                writer.WriteBoolean("isSolidFill", hatch.IsSolidFill);
                if (hatch.IsGradient)
                {
                    writer.WriteBoolean("isGradient", true);
                    if (hatch.Gradient is { } gradient)
                    {
                        writer.WriteStartObject("gradient");
                        writer.WriteString("name", gradient.Name);
                        writer.WritePropertyName("angleRadians");
                        WriteFiniteNumber(writer, gradient.AngleRadians);
                        writer.WritePropertyName("shift");
                        WriteFiniteNumber(writer, gradient.Shift);
                        writer.WriteBoolean("isSingleColor", gradient.IsSingleColor);
                        writer.WritePropertyName("tint");
                        WriteFiniteNumber(writer, gradient.Tint);
                        writer.WriteStartArray("stops");
                        foreach (var stop in gradient.Stops)
                        {
                            writer.WriteStartObject();
                            writer.WritePropertyName("position");
                            WriteFiniteNumber(writer, stop.Position);
                            writer.WriteNumber("colorIndex", stop.ColorIndex);
                            writer.WriteNumber("packedColor", stop.PackedColor);
                            writer.WriteNumber("rgb", stop.Rgb);
                            writer.WriteNumber("colorByte", stop.ColorByte);
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                        writer.WriteEndObject();
                    }
                }

                writer.WriteBoolean("isAssociative", hatch.IsAssociative);
                writer.WriteNumber("style", hatch.Style);
                writer.WriteNumber("elevation", double.IsFinite(hatch.Elevation) ? Math.Round(hatch.Elevation, 6) : 0);
                writer.WriteNumber("loopCount", hatch.Loops.Count);
                writer.WriteEndObject();
            }

            static void WriteFiniteNumber(Utf8JsonWriter w, double value)
            {
                if (double.IsFinite(value))
                {
                    w.WriteNumberValue(Math.Round(value, 6));
                }
                else
                {
                    w.WriteNullValue();
                }
            }

            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();

        writer.WriteStartArray("sections");
        foreach (var section in document.Sections)
        {
            writer.WriteStartObject();
            writer.WriteString("name", section.Name);
            writer.WriteNumber("size", section.Size);
            writer.WriteNumber("pageCount", section.PageCount);
            writer.WriteNumber("maxPageSize", section.MaxPageSize);
            writer.WriteNumber("compression", section.Compression);
            writer.WriteNumber("encryption", section.Encryption);
            writer.WriteNumber("sectionId", section.SectionId);
            if (options.IncludeSectionContents && IsIncluded(section.Name, options))
            {
                try
                {
                    var bytes = document.ReadSection(section.Name, options.ReportDiagnostic);
                    writer.WriteString("contentBase64", Convert.ToBase64String(bytes));
                }
                catch (DwgException ex)
                {
                    writer.WriteString("readError", ex.Message);
                    options.ReportDiagnostic?.Invoke($"{section.Name}: {ex.Message}");
                }
            }

            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    // INSERT and MINSERT: block name, placement and attribute values. Each ATTRIB also keeps its own entry in
    // "entities", which the handle identifies.
    private static void WriteBlockReference(Utf8JsonWriter writer, DwgEntity entity)
    {
        if (entity.BlockName is { } blockName)
        {
            writer.WriteString("block", blockName);
        }

        if (entity.Insert is { } insert)
        {
            writer.WriteStartObject("insert");
            // A non-finite value is written as null; "geometry" holds the same values and reports them.
            WritePoint3D(writer, "insertionPoint", insert.InsertionPoint);
            WritePoint3D(writer, "scale", insert.Scale);
            WriteNumberOrNull(writer, "rotation", insert.Rotation);
            WritePoint3D(writer, "extrusion", insert.Extrusion);
            if (entity.TypeCode == 0x08)
            {
                writer.WriteNumber("columnCount", insert.ColumnCount);
                writer.WriteNumber("rowCount", insert.RowCount);
                WriteNumberOrNull(writer, "columnSpacing", insert.ColumnSpacing);
                WriteNumberOrNull(writer, "rowSpacing", insert.RowSpacing);
            }

            writer.WriteEndObject();
        }

        writer.WriteStartArray("attributes");
        foreach (var attribute in entity.Attributes)
        {
            writer.WriteStartObject();
            writer.WriteString("handle", attribute.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("tag", attribute.Attrib?.Tag);
            writer.WriteString("value", attribute.Text);
            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
    }

    // Utf8JsonWriter retains pending bytes until Flush when backed by a Stream.
    private static void FlushWhenReady(Utf8JsonWriter writer)
    {
        if (writer.BytesPending >= FlushThreshold) writer.Flush();
    }

    private static bool IsIncluded(string name, DwgJsonExportOptions options) =>
        options.SectionsToInclude.Count == 0 || options.SectionsToInclude.Contains(name);

    /// <summary>Header handle references as hex strings, omitting null and absent references.</summary>
    private static void WriteHeaderHandles(Utf8JsonWriter writer, DwgHeaderHandles handles)
    {
        writer.WriteStartObject("handles");
        WriteHandle("currentLayer", handles.CurrentLayer);
        WriteHandle("currentTextStyle", handles.CurrentTextStyle);
        WriteHandle("currentLinetype", handles.CurrentLinetype);
        WriteHandle("currentMaterial", handles.CurrentMaterial);
        WriteHandle("currentDimStyle", handles.CurrentDimStyle);
        WriteHandle("currentMlineStyle", handles.CurrentMlineStyle);
        WriteHandle("blockControl", handles.BlockControl);
        WriteHandle("layerControl", handles.LayerControl);
        WriteHandle("styleControl", handles.StyleControl);
        WriteHandle("linetypeControl", handles.LinetypeControl);
        WriteHandle("viewControl", handles.ViewControl);
        WriteHandle("ucsControl", handles.UcsControl);
        WriteHandle("vportControl", handles.VportControl);
        WriteHandle("appIdControl", handles.AppIdControl);
        WriteHandle("dimStyleControl", handles.DimStyleControl);
        WriteHandle("groupDictionary", handles.GroupDictionary);
        WriteHandle("mlineStyleDictionary", handles.MlineStyleDictionary);
        WriteHandle("namedObjectsDictionary", handles.NamedObjectsDictionary);
        WriteHandle("layoutsDictionary", handles.LayoutsDictionary);
        WriteHandle("plotSettingsDictionary", handles.PlotSettingsDictionary);
        WriteHandle("plotStylesDictionary", handles.PlotStylesDictionary);
        WriteHandle("materialsDictionary", handles.MaterialsDictionary);
        WriteHandle("colorsDictionary", handles.ColorsDictionary);
        WriteHandle("visualStyleDictionary", handles.VisualStyleDictionary);
        WriteHandle("paperSpaceBlockRecord", handles.PaperSpaceBlockRecord);
        WriteHandle("modelSpaceBlockRecord", handles.ModelSpaceBlockRecord);
        WriteHandle("byLayerLinetype", handles.ByLayerLinetype);
        WriteHandle("byBlockLinetype", handles.ByBlockLinetype);
        WriteHandle("continuousLinetype", handles.ContinuousLinetype);
        writer.WriteEndObject();

        void WriteHandle(string name, ulong handle)
        {
            if (handle != 0)
            {
                writer.WriteString(name, handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }

    // Every header variable by name. Handles are hex strings and true colours #RRGGBB, as elsewhere in the
    // export. Returns the number of non-finite values written as null.
    private static int WriteHeaderVariableMap(Utf8JsonWriter writer, IReadOnlyDictionary<string, object> variables)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        int nonFinite = 0;
        writer.WriteStartObject("variables");
        foreach (var (name, value) in variables)
        {
            switch (value)
            {
                case bool flag: writer.WriteBoolean(name, flag); break;
                case byte number: writer.WriteNumber(name, number); break;
                case short number: writer.WriteNumber(name, number); break;
                case int number: writer.WriteNumber(name, number); break;
                case long number: writer.WriteNumber(name, number); break;
                case DwgInsUnits units: writer.WriteNumber(name, (ushort)units); break;
                case double number: nonFinite += WriteNumberOrNull(writer, name, number); break;
                case DwgPoint2D point: nonFinite += WritePoint2D(writer, name, point); break;
                case DwgPoint3D point: nonFinite += WritePoint3D(writer, name, point); break;
                case string text: writer.WriteString(name, text); break;
                case uint rgb: writer.WriteString(name, $"#{rgb:X6}"); break;
                case ulong handle: writer.WriteString(name, handle.ToString("X", invariant)); break;
                case DateTime time: writer.WriteString(name, time.ToString("O", invariant)); break;
                case TimeSpan duration: writer.WriteString(name, duration.ToString("c", invariant)); break;
                default: throw new InvalidOperationException($"Header variable {name} has an unexpected type.");
            }
        }

        writer.WriteEndObject();
        return nonFinite;
    }

    // Writes the point; a non-finite component is written as null. Returns the number of such components.
    private static int WritePoint2D(Utf8JsonWriter writer, string propertyName, DwgPoint2D point)
    {
        writer.WriteStartObject(propertyName);
        int nonFinite = WriteNumberOrNull(writer, "x", point.X) + WriteNumberOrNull(writer, "y", point.Y);
        writer.WriteEndObject();
        return nonFinite;
    }

    // Writes the point; a non-finite component is written as null. Returns the number of such components.
    private static int WritePoint3D(Utf8JsonWriter writer, string propertyName, DwgPoint3D point)
    {
        writer.WriteStartObject(propertyName);
        int nonFinite = WriteNumberOrNull(writer, "x", point.X) + WriteNumberOrNull(writer, "y", point.Y)
            + WriteNumberOrNull(writer, "z", point.Z);
        writer.WriteEndObject();
        return nonFinite;
    }

    // Writes a finite value unchanged and anything else as null; returns 1 when the value was not finite.
    private static int WriteNumberOrNull(Utf8JsonWriter writer, string propertyName, double value)
    {
        if (double.IsFinite(value))
        {
            writer.WriteNumber(propertyName, value);
            return 0;
        }

        writer.WriteNull(propertyName);
        return 1;
    }
}
