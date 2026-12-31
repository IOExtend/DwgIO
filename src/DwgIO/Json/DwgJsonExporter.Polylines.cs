using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

public static partial class DwgJsonExporter
{
    private static void WriteMesh(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
        if (entity.PolyfaceMesh is { } polyface)
        {
            writer.WriteStartObject("polyfaceMesh");
            writer.WriteNumber("declaredVertexCount", polyface.DeclaredVertexCount);
            writer.WriteNumber("declaredFaceCount", polyface.DeclaredFaceCount);
            int nonFinite = WritePointArrays(writer, "vertices", polyface.Vertices);
            writer.WriteStartArray("faces");
            foreach (var face in polyface.Faces)
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(face.Vertex1);
                writer.WriteNumberValue(face.Vertex2);
                writer.WriteNumberValue(face.Vertex3);
                writer.WriteNumberValue(face.Vertex4);
                writer.WriteEndArray();
                FlushWhenReady(writer);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            ReportNonFiniteValues(options, entity, "polyfaceMesh", nonFinite);
        }

        if (entity.PolygonMesh is { } polygon)
        {
            writer.WriteStartObject("polygonMesh");
            writer.WriteNumber("flags", polygon.Flags);
            writer.WriteNumber("curveType", polygon.CurveType);
            writer.WriteNumber("mVertexCount", polygon.MVertexCount);
            writer.WriteNumber("nVertexCount", polygon.NVertexCount);
            writer.WriteNumber("mDensity", polygon.MDensity);
            writer.WriteNumber("nDensity", polygon.NDensity);
            int nonFinite = WritePointArrays(writer, "vertices", polygon.Vertices);
            writer.WriteStartArray("vertexFlags");
            foreach (byte flags in polygon.VertexFlags)
            {
                writer.WriteNumberValue(flags);
                FlushWhenReady(writer);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            ReportNonFiniteValues(options, entity, "polygonMesh", nonFinite);
        }
    }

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

            if (entity.LwPolylineVertexIds is { } ids)
            {
                writer.WriteStartArray("lwPolylineVertexIds");
                foreach (int id in ids)
                {
                    writer.WriteNumberValue(id);
                    FlushWhenReady(writer);
                }
                writer.WriteEndArray();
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

            // Identifiers are stored per verified vertex, including a single one that is too short to be drawn.
            if (entity.Polyline2dVertexIds is { } vertexIds && entity.Polyline2dChildHandles is { Length: > 1 } idChildren
                && vertexIds.Count == idChildren.Length - 1 && vertexIds.Any(f => f != 0))
            {
                writer.WriteStartArray("polyline2dVertexIds");
                foreach (int id in vertexIds)
                {
                    writer.WriteNumberValue(id);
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
