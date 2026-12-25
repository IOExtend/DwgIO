using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

public static partial class DwgJsonExporter
{
    private static void WritePolyline(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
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
    }
}
