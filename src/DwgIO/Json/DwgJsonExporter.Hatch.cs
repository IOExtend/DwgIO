using System.Globalization;
using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

public static partial class DwgJsonExporter
{
    private static void WriteHatch(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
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

            // The members above keep their rounding; the ones below are written as stored.
            int nonFinite = WritePointArray(writer, "extrusion", hatch.Extrusion)
                + WriteHatchPattern(writer, hatch)
                + WriteHatchLoops(writer, hatch.Loops);
            writer.WriteEndObject();
            ReportNonFiniteValues(options, entity, "hatch", nonFinite);
        }
    }

    private static int WriteHatchPattern(Utf8JsonWriter writer, DwgHatchData hatch)
    {
        int nonFinite = 0;
        if (hatch.PatternType is int patternType)
        {
            writer.WriteNumber("patternType", patternType);
        }

        // The angle, scale and double flag are stored together, and only when the fill is not solid.
        if (hatch.IsDouble is bool isDouble)
        {
            nonFinite += WriteNumberOrNull(writer, "angleRadians", hatch.AngleRadians)
                + WriteNumberOrNull(writer, "scaleSpacing", hatch.ScaleSpacing);
            writer.WriteBoolean("isDouble", isDouble);
        }

        if (hatch.PatternLines is { } lines)
        {
            writer.WriteStartArray("patternLines");
            foreach (var line in lines)
            {
                writer.WriteStartObject();
                nonFinite += WriteNumberOrNull(writer, "angleRadians", line.AngleRadians)
                    + WritePointArray(writer, "basePoint", line.BasePoint)
                    + WritePointArray(writer, "offset", line.Offset)
                    + WriteNumberArray(writer, "dashLengths", line.DashLengths);
                writer.WriteEndObject();
                FlushWhenReady(writer);
            }

            writer.WriteEndArray();
        }

        if (hatch.PixelSize is double pixelSize)
        {
            nonFinite += WriteNumberOrNull(writer, "pixelSize", pixelSize);
        }

        if (hatch.SeedPoints is { } seedPoints)
        {
            nonFinite += WritePointArrays(writer, "seedPoints", seedPoints);
        }

        return nonFinite;
    }

    /// <summary>Writes the stored paths. The sampled points are left out, as they follow from the stored data.</summary>
    private static int WriteHatchLoops(Utf8JsonWriter writer, IReadOnlyList<DwgHatchLoop> loops)
    {
        int nonFinite = 0;
        writer.WriteStartArray("loops");
        foreach (var loop in loops)
        {
            writer.WriteStartObject();
            writer.WriteNumber("flags", loop.Flags);
            writer.WriteBoolean("isClosed", loop.IsClosed);
            if (loop.Edges is { } edges)
            {
                writer.WriteStartArray("edges");
                foreach (var edge in edges)
                {
                    nonFinite += WriteHatchEdge(writer, edge);
                    FlushWhenReady(writer);
                }

                writer.WriteEndArray();
            }

            if (loop.Vertices is { } vertices)
            {
                writer.WriteStartArray("vertices");
                foreach (var vertex in vertices)
                {
                    nonFinite += WriteValues(writer, [vertex.X, vertex.Y, vertex.Bulge]);
                    FlushWhenReady(writer);
                }

                writer.WriteEndArray();
            }

            if (loop.BoundaryHandles is { } handles)
            {
                writer.WriteStartArray("boundaryHandles");
                foreach (ulong handle in handles)
                {
                    writer.WriteStringValue(handle.ToString("X", CultureInfo.InvariantCulture));
                    FlushWhenReady(writer);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        return nonFinite;
    }

    private static int WriteHatchEdge(Utf8JsonWriter writer, DwgHatchEdge edge)
    {
        int nonFinite = 0;
        writer.WriteStartObject();
        switch (edge)
        {
            case DwgHatchLineEdge line:
                writer.WriteString("kind", "line");
                nonFinite = WritePointArray(writer, "start", line.Start) + WritePointArray(writer, "end", line.End);
                break;
            case DwgHatchArcEdge arc:
                writer.WriteString("kind", "arc");
                nonFinite = WritePointArray(writer, "center", arc.Center)
                    + WriteNumberOrNull(writer, "radius", arc.Radius)
                    + WriteNumberOrNull(writer, "startAngleRadians", arc.StartAngleRadians)
                    + WriteNumberOrNull(writer, "endAngleRadians", arc.EndAngleRadians);
                writer.WriteBoolean("isCounterClockwise", arc.IsCounterClockwise);
                break;
            case DwgHatchEllipseEdge ellipse:
                writer.WriteString("kind", "ellipse");
                nonFinite = WritePointArray(writer, "center", ellipse.Center)
                    + WritePointArray(writer, "majorAxisEndPoint", ellipse.MajorAxisEndPoint)
                    + WriteNumberOrNull(writer, "axisRatio", ellipse.AxisRatio)
                    + WriteNumberOrNull(writer, "startAngleRadians", ellipse.StartAngleRadians)
                    + WriteNumberOrNull(writer, "endAngleRadians", ellipse.EndAngleRadians);
                writer.WriteBoolean("isCounterClockwise", ellipse.IsCounterClockwise);
                break;
            case DwgHatchSplineEdge spline:
                writer.WriteString("kind", "spline");
                writer.WriteNumber("degree", spline.Degree);
                writer.WriteBoolean("isRational", spline.IsRational);
                writer.WriteBoolean("isPeriodic", spline.IsPeriodic);
                nonFinite = WriteNumberArray(writer, "knots", spline.Knots)
                    + WritePointArrays(writer, "controlPoints", spline.ControlPoints)
                    + (spline.Weights is { } weights ? WriteNumberArray(writer, "weights", weights) : 0)
                    + WritePointArrays(writer, "fitPoints", spline.FitPoints)
                    + (spline.StartTangent is { } start ? WritePointArray(writer, "startTangent", start) : 0)
                    + (spline.EndTangent is { } end ? WritePointArray(writer, "endTangent", end) : 0);
                break;
        }

        writer.WriteEndObject();
        return nonFinite;
    }
}
