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
            writer.WriteEndObject();
        }
    }
}
