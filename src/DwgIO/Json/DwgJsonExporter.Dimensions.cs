using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

public static partial class DwgJsonExporter
{
    private static void WriteDimension(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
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

            // The members above keep their rounding; the ones below are written as stored.
            int nonFinite = WriteNumberOrNull(writer, "elevation", dim.Elevation)
                + WritePointArray(writer, "extrusion", dim.Extrusion)
                + WriteOptional(writer, "xLine1Point", dim.XLine1Point)
                + WriteOptional(writer, "xLine2Point", dim.XLine2Point)
                + WriteNumberOrNull(writer, "textRotationRadians", dim.TextRotationRadians)
                + WriteNumberOrNull(writer, "horizontalDirectionRadians", dim.HorizontalDirectionRadians)
                + WritePointArray(writer, "blockScale", dim.BlockScale)
                + WriteNumberOrNull(writer, "blockRotationRadians", dim.BlockRotationRadians)
                + WritePointArray(writer, "blockInsertionPoint", dim.BlockInsertionPoint);
            writer.WriteNumber("attachmentPoint", dim.AttachmentPoint);
            writer.WriteNumber("lineSpacingStyle", dim.LineSpacingStyle);
            nonFinite += WriteNumberOrNull(writer, "lineSpacingFactor", dim.LineSpacingFactor);
            WriteOptional(writer, "flipArrow1", dim.FlipArrow1);
            WriteOptional(writer, "flipArrow2", dim.FlipArrow2);
            WriteHandle(writer, "styleHandle", dim.StyleHandle);
            WriteHandle(writer, "blockHandle", entity.BlockHeaderHandle);

            WriteOptional(writer, "isOrdinateX", dim.IsOrdinateX);
            nonFinite += WriteOptional(writer, "extensionLineAngleRadians", dim.ExtensionLineAngleRadians)
                + WriteOptional(writer, "rotationRadians", dim.RotationRadians)
                + WriteOptional(writer, "vertexPoint", dim.VertexPoint)
                + WriteOptional(writer, "secondLineStartPoint", dim.SecondLineStartPoint)
                + (dim.DimensionArcPoint is { } arcPoint ? WritePointArray(writer, "dimensionArcPoint", arcPoint) : 0)
                + WriteOptional(writer, "curvePoint", dim.CurvePoint)
                + WriteOptional(writer, "leaderLength", dim.LeaderLength);
            WriteOptional(writer, "isPartialArc", dim.IsPartialArc);
            nonFinite += WriteOptional(writer, "arcStartAngleRadians", dim.ArcStartAngleRadians)
                + WriteOptional(writer, "arcEndAngleRadians", dim.ArcEndAngleRadians);
            WriteOptional(writer, "hasArcLeader", dim.HasArcLeader);
            nonFinite += WriteOptional(writer, "arcLeaderPoint1", dim.ArcLeaderPoint1)
                + WriteOptional(writer, "arcLeaderPoint2", dim.ArcLeaderPoint2);
            writer.WriteEndObject();
            ReportNonFiniteValues(options, entity, "dimension", nonFinite);
        }
    }

    private static int WriteOptional(Utf8JsonWriter writer, string propertyName, double? value) =>
        value is double number ? WriteNumberOrNull(writer, propertyName, number) : 0;

    private static int WriteOptional(Utf8JsonWriter writer, string propertyName, DwgPoint3D? value) =>
        value is { } point ? WritePointArray(writer, propertyName, point) : 0;

    private static void WriteOptional(Utf8JsonWriter writer, string propertyName, bool? value)
    {
        if (value is bool flag)
        {
            writer.WriteBoolean(propertyName, flag);
        }
    }
}
