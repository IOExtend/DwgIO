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
            writer.WriteEndObject();
        }
    }
}
